#if !DISABLE_ADDRESSABLES
using Cysharp.Threading.Tasks;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using System.IO;
using Unity.Scripting.LifecycleManagement;

namespace Insthync.AddressableAssetTools
{
    [AutoStaticsCleanup]
    public partial class AddressableAssetDownloadManager : MonoBehaviour
    {
        // Warmed shader variant collections stay loaded for the app lifetime: releasing one can unload its shaders
        // (and their compiled programs) when no loaded content uses them yet, which undoes the warm up.
        private static readonly Dictionary<object, AsyncOperationHandle<ShaderVariantCollection>> s_warmedShaderVariantCollections =
            new Dictionary<object, AsyncOperationHandle<ShaderVariantCollection>>();

        public string remoteConfigUrl;
        public string cachedClientConfigFileName = "cachedAddressableConfig.json";
        public AssetReferenceDownloadManagerSettings settingsAssetReference;
        [Header("Events")]
        public UnityEvent onStart = new UnityEvent();
        public UnityEvent onEnd = new UnityEvent();
        public UnityEvent onFileSizeRetrieving = new UnityEvent();
        public UnityEvent<AsyncOperationStatus, System.Exception> onUnableToCheckForCatalogUpdates = new UnityEvent<AsyncOperationStatus, System.Exception>();
        public UnityEvent<List<string>, AsyncOperationStatus, System.Exception> onUnableToUpdateCatalogs = new UnityEvent<List<string>, AsyncOperationStatus, System.Exception>();
        public UnityEvent<AsyncOperationStatus, System.Exception> onUnableToLoadSettings = new UnityEvent<AsyncOperationStatus, System.Exception>();
        public UnityEvent<object, AsyncOperationStatus, System.Exception> onUnableToInitialObject = new UnityEvent<object, AsyncOperationStatus, System.Exception>();
        public AddressableAssetFileSizeEvent onFileSizeRetrieved = new AddressableAssetFileSizeEvent();
        public AddressableAssetTotalProgressEvent onDepsDownloading = new AddressableAssetTotalProgressEvent();
        public AddressableAssetTotalProgressEvent onDepsDownloaded = new AddressableAssetTotalProgressEvent();
        public AddressableAssetDownloadProgressEvent onDepsFileDownloading = new AddressableAssetDownloadProgressEvent();
        public System.Action<System.Exception> onDepsDownloadError;
        public UnityEvent onDownloadedAll = new UnityEvent();

        public long FileSize { get; protected set; } = 0;
        public int LoadedCount { get; protected set; } = 0;
        public int TotalCount { get; protected set; } = 0;
        public string CachedClientConfigPath => Path.Combine(Application.persistentDataPath, cachedClientConfigFileName);

        // Unity would create an empty instance for a serialized field, which hides that the config is not available
        [System.NonSerialized]
        public AddressableRemoteConfig _remoteConfig;

        private async void Start()
        {
            try
            {
                await StartAsync();
            }
            catch (System.OperationCanceledException) when (this == null)
            {
                // Destroyed while a step was running or waiting for its next try
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                onDepsDownloadError?.Invoke(ex);
            }
        }

        private async UniTask StartAsync()
        {
            var cancellationToken = this.GetCancellationTokenOnDestroy();
            await UniTask.Yield(cancellationToken);
            onStart?.Invoke();

            await LoadRemoteConfig(cancellationToken);

            if (_remoteConfig != null && _remoteConfig.replaceRuntimeProperties != null)
            {
                foreach (KeyValuePair<string, string> kv in _remoteConfig.replaceRuntimeProperties)
                {
                    AddressablesRuntimeProperties.SetPropertyValue(kv.Key, kv.Value);
                }
            }

            SetupCatalogTimeouts();
            await RunStep(AddressableAssetDownloadStep.Initialize, InitializeAddressables, cancellationToken);
            await UpdateCatalogs(cancellationToken);
            AddressableAssetsManager.ClearResourceLocationCache();

            // Downloads
            Debug.Log("Start assets downloading...");
            TotalCount = 1;
            await RunStep(AddressableAssetDownloadStep.DownloadBundles, DownloadAllBundles, cancellationToken);
            LoadedCount++;

            await UniTask.Yield(cancellationToken);
            onDownloadedAll?.Invoke();

            // Read settings to find which assets will be instantiated
            Debug.Log("Read addressable asset download manager settings.");
            AddressableAssetDownloadManagerSettings settings = null;
            AsyncOperationHandle<AddressableAssetDownloadManagerSettings> loadSettingsHandle = default;
            await RunStep(AddressableAssetDownloadStep.LoadSettings, async () =>
            {
                loadSettingsHandle = settingsAssetReference.LoadAssetAsync();
                await loadSettingsHandle.Task;
                if (loadSettingsHandle.Status == AsyncOperationStatus.Succeeded && loadSettingsHandle.Result != null)
                {
                    settings = loadSettingsHandle.Result;
                    return;
                }
                System.Exception exception = loadSettingsHandle.OperationException ?? new System.Exception("Unable to load addressable asset download manager settings.");
                AsyncOperationStatus status = loadSettingsHandle.Status;
                // The asset reference refuses to load again until its failed handle is released
                settingsAssetReference.ReleaseAsset();
                onUnableToLoadSettings?.Invoke(status, exception);
                throw exception;
            }, cancellationToken);
            try
            {
                // Instantiates
                for (int i = 0; i < settings.InitialObjects.Count; ++i)
                {
                    AssetReference assetRef = settings.InitialObjects[i];
                    if (assetRef == null)
                    {
                        Debug.LogWarning($"Null initial object {i}, skipping...");
                        continue;
                    }
                    object runtimeKey = assetRef.RuntimeKey;
                    Debug.Log($"Initializing {runtimeKey}");
                    AsyncOperationHandle<GameObject> instantiateOp = Addressables.InstantiateAsync(runtimeKey);
                    try
                    {
                        await instantiateOp.Task;
                        if (instantiateOp.Status != AsyncOperationStatus.Succeeded)
                        {
                            onUnableToInitialObject.Invoke(runtimeKey, instantiateOp.Status, instantiateOp.OperationException);
                            if (instantiateOp.IsValid())
                                Addressables.Release(instantiateOp);
                            continue;
                        }
                        GameObject instance = instantiateOp.Result;
                        if (instance.GetComponent<AssetReferenceReleaser>() == null)
                            instance.AddComponent<AssetReferenceReleaser>();
                        Debug.Log($"Initialized {instance.name}");
                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogError($"Unable to initialize {runtimeKey} {ex.Message}\n{ex.StackTrace}");
                        onUnableToInitialObject.Invoke(runtimeKey, instantiateOp.Status, ex);
                        if (instantiateOp.IsValid())
                            Addressables.Release(instantiateOp);
                    }
                }

                // Warmup shader variant collections
                for (int i = 0; i < settings.ShaderVariantCollections.Count; ++i)
                {
                    AssetReferenceShaderVariantCollection svcRef = settings.ShaderVariantCollections[i];
                    if (svcRef == null)
                    {
                        Debug.LogWarning($"Null shader variant collection {i}, skipping...");
                        continue;
                    }
                    object runtimeKey = svcRef.RuntimeKey;
                    if (s_warmedShaderVariantCollections.ContainsKey(runtimeKey))
                    {
                        // Loading its AssetReference again would fail while the first load is retained
                        Debug.Log($"Shader variant collection {runtimeKey} is already warmed up");
                        continue;
                    }
                    Debug.Log($"Warming up shader variant collection {runtimeKey}");
                    AsyncOperationHandle<ShaderVariantCollection> loadSvcOp = svcRef.LoadAssetAsync<ShaderVariantCollection>();
                    bool retained = false;
                    try
                    {
                        ShaderVariantCollection svc = await loadSvcOp.Task;
                        if (loadSvcOp.Status != AsyncOperationStatus.Succeeded)
                        {
                            Debug.LogError($"Unable to load shader variant collection {runtimeKey} {loadSvcOp.OperationException}");
                            continue;
                        }
                        // Unity 7 marks WarmUp obsolete in favour of GraphicsStateCollection. That warms up a different,
                        // recorded asset, not the ShaderVariantCollections these settings list, so keep calling WarmUp.
#pragma warning disable CS0618
                        svc.WarmUp();
#pragma warning restore CS0618
                        s_warmedShaderVariantCollections[runtimeKey] = loadSvcOp;
                        retained = true;
                        Debug.Log($"Warmed up shader variant collection {svc.name}");
                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogError($"Unable to load shader variant collection {runtimeKey} {ex.Message}\n{ex.StackTrace}");
                    }
                    finally
                    {
                        if (!retained && loadSvcOp.IsValid())
                            Addressables.Release(loadSvcOp);
                    }
                }
            }
            finally
            {
                if (loadSettingsHandle.IsValid())
                    Addressables.Release(loadSettingsHandle);
            }
            onEnd?.Invoke();
        }

        private void OnDestroy()
        {
            onStart?.RemoveAllListeners();
            onStart = null;
            onEnd?.RemoveAllListeners();
            onEnd = null;
            onFileSizeRetrieving?.RemoveAllListeners();
            onFileSizeRetrieving = null;
            onFileSizeRetrieved?.RemoveAllListeners();
            onFileSizeRetrieved = null;
            onDepsDownloading?.RemoveAllListeners();
            onDepsDownloading = null;
            onDepsFileDownloading?.RemoveAllListeners();
            onDepsFileDownloading = null;
            onDepsDownloaded?.RemoveAllListeners();
            onDepsDownloaded = null;
            onDepsDownloadError = null;
            onDownloadedAll?.RemoveAllListeners();
            onDownloadedAll = null;
        }

        protected virtual void OnFileSizeRetrieving()
        {
            FileSize = 0;
            onFileSizeRetrieving?.Invoke();
        }

        protected virtual void OnFileSizeRetrieved(long fileSize)
        {
            FileSize = fileSize;
            onFileSizeRetrieved?.Invoke(fileSize);
        }

        protected virtual void OnDepsDownloading()
        {
            onDepsDownloading?.Invoke(LoadedCount, TotalCount);
        }

        protected virtual void OnDepsFileDownloading(long downloadSize, long fileSize, float percentComplete)
        {
            onDepsFileDownloading?.Invoke(downloadSize, fileSize, percentComplete);
        }

        protected virtual void OnDepsDownloaded()
        {
            onDepsDownloaded?.Invoke(LoadedCount, TotalCount);
        }

        protected virtual void OnDepsDownloadError(System.Exception ex)
        {
            onDepsDownloadError?.Invoke(ex);
        }

        public static async Task<SceneInstance> DownloadAndLoadScene(
            object runtimeKey,
            LoadSceneParameters loadSceneParameters,
            System.Action onFileSizeRetrieving,
            AddressableAssetFileSizeDelegate onFileSizeRetrieved,
            System.Action onDepsDownloading,
            AddressableAssetDownloadProgressDelegate onDepsFileDownloading,
            System.Action onDepsDownloaded,
            System.Action<System.Exception> onError)
        {
            await Download(runtimeKey, onFileSizeRetrieving, onFileSizeRetrieved, onDepsDownloading, onDepsFileDownloading, onDepsDownloaded, onError);
            AsyncOperationHandle<SceneInstance> loadSceneOp = Addressables.LoadSceneAsync(runtimeKey, loadSceneParameters);
            try
            {
                while (!loadSceneOp.IsDone)
                    await UniTask.Yield();
                if (loadSceneOp.Status != AsyncOperationStatus.Succeeded)
                    throw loadSceneOp.OperationException ?? new System.Exception($"Unable to load addressable scene: {runtimeKey}");
                return loadSceneOp.Result;
            }
            catch
            {
                if (loadSceneOp.IsValid())
                    Addressables.Release(loadSceneOp);
                throw;
            }
        }

        public static async Task<GameObject> DownloadAndInstantiate(
            object runtimeKey,
            System.Action onFileSizeRetrieving,
            AddressableAssetFileSizeDelegate onFileSizeRetrieved,
            System.Action onDepsDownloading,
            AddressableAssetDownloadProgressDelegate onDepsFileDownloading,
            System.Action onDepsDownloaded,
            System.Action<System.Exception> onError)
        {
            await Download(runtimeKey, onFileSizeRetrieving, onFileSizeRetrieved, onDepsDownloading, onDepsFileDownloading, onDepsDownloaded, onError);
            AsyncOperationHandle<GameObject> instantiateOp = Addressables.InstantiateAsync(runtimeKey);
            try
            {
                while (!instantiateOp.IsDone)
                    await UniTask.Yield();
                if (instantiateOp.Status != AsyncOperationStatus.Succeeded)
                    throw instantiateOp.OperationException ?? new System.Exception($"Unable to instantiate addressable asset: {runtimeKey}");
                return instantiateOp.Result;
            }
            catch
            {
                if (instantiateOp.IsValid())
                    Addressables.Release(instantiateOp);
                throw;
            }
        }

        public static async Task Download(
            object runtimeKey,
            System.Action onFileSizeRetrieving,
            AddressableAssetFileSizeDelegate onFileSizeRetrieved,
            System.Action onDepsDownloading,
            AddressableAssetDownloadProgressDelegate onDepsFileDownloading,
            System.Action onDepsDownloaded,
            System.Action<System.Exception> onError)
        {
            await DownloadInternal(
                () => Addressables.GetDownloadSizeAsync(runtimeKey),
                () => Addressables.DownloadDependenciesAsync(runtimeKey),
                onFileSizeRetrieving, onFileSizeRetrieved, onDepsDownloading,
                onDepsFileDownloading, onDepsDownloaded, onError);
        }

        public static async Task DownloadMany(
            IEnumerable runtimeKeys,
            System.Action onFileSizeRetrieving,
            AddressableAssetFileSizeDelegate onFileSizeRetrieved,
            System.Action onDepsDownloading,
            AddressableAssetDownloadProgressDelegate onDepsFileDownloading,
            System.Action onDepsDownloaded,
            System.Action<System.Exception> onError)
        {
            await DownloadInternal(
                () => Addressables.GetDownloadSizeAsync(runtimeKeys),
                () => Addressables.DownloadDependenciesAsync(runtimeKeys, Addressables.MergeMode.Union),
                onFileSizeRetrieving, onFileSizeRetrieved, onDepsDownloading,
                onDepsFileDownloading, onDepsDownloaded, onError);
        }

        private static async Task DownloadInternal(
            System.Func<AsyncOperationHandle<long>> getSize,
            System.Func<AsyncOperationHandle> download,
            System.Action onFileSizeRetrieving,
            AddressableAssetFileSizeDelegate onFileSizeRetrieved,
            System.Action onDepsDownloading,
            AddressableAssetDownloadProgressDelegate onDepsFileDownloading,
            System.Action onDepsDownloaded,
            System.Action<System.Exception> onError)
        {
            try
            {
                onFileSizeRetrieving?.Invoke();
                long fileSize;
                AsyncOperationHandle<long> getSizeOp = default;
                try
                {
                    getSizeOp = getSize();
                    while (!getSizeOp.IsDone)
                        await UniTask.Yield();
                    if (getSizeOp.Status != AsyncOperationStatus.Succeeded)
                        throw getSizeOp.OperationException ?? new System.Exception("Unable to get addressable download size.");
                    fileSize = getSizeOp.Result;
                }
                finally
                {
                    if (getSizeOp.IsValid())
                        Addressables.Release(getSizeOp);
                }

                onFileSizeRetrieved?.Invoke(fileSize);
                onDepsDownloading?.Invoke();
                if (fileSize > 0)
                {
                    AsyncOperationHandle downloadOp = default;
                    try
                    {
                        downloadOp = download();
                        while (!downloadOp.IsDone)
                        {
                            await UniTask.Yield();
                            if (!downloadOp.IsDone)
                            {
                                float percent = Mathf.Clamp01(downloadOp.GetDownloadStatus().Percent);
                                onDepsFileDownloading?.Invoke((long)(percent * fileSize), fileSize, percent);
                            }
                        }
                        if (downloadOp.Status != AsyncOperationStatus.Succeeded)
                            throw downloadOp.OperationException ?? new System.Exception("Unable to download addressable dependencies.");
                    }
                    finally
                    {
                        if (downloadOp.IsValid())
                            Addressables.Release(downloadOp);
                    }
                }

                onDepsFileDownloading?.Invoke(fileSize, fileSize, 1f);
                onDepsDownloaded?.Invoke();
            }
            catch (System.Exception ex)
            {
                onError?.Invoke(ex);
                throw;
            }
        }
    }
}
#endif
