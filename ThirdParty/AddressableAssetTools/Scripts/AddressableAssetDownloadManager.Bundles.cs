#if !DISABLE_ADDRESSABLES
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Insthync.AddressableAssetTools
{
    public partial class AddressableAssetDownloadManager
    {
        private async UniTask DownloadAllBundles()
        {
            List<IResourceLocation> bundles = CollectDownloadBundles(Addressables.ResourceLocators, bundleStallTimeout, bundleRetryCount);
            // The step reports the error, once it is out of tries
            await DownloadInternal(
                () => Addressables.GetDownloadSizeAsync(CreateDownloadSizeRoot(bundles)),
                () => Addressables.DownloadDependenciesAsync(bundles),
                OnFileSizeRetrieving, OnFileSizeRetrieved, OnDepsDownloading,
                OnDepsFileDownloading, OnDepsDownloaded, null);
        }

        /// <summary>
        /// Finds every bundle in the catalogs. Downloading by key takes the timeout and retry count of the bundle's
        /// group, which are 0 (wait forever, never retry) unless the project set them, so these are locations to
        /// download from which have their own.
        /// </summary>
        internal static List<IResourceLocation> CollectDownloadBundles(IEnumerable<IResourceLocator> locators, int stallTimeout, int retryCount)
        {
            var bundles = new List<IResourceLocation>();
            var identities = new HashSet<(string, string, string)>();
            var visited = new HashSet<IResourceLocation>();
            var pending = new Stack<IResourceLocation>();
            foreach (IResourceLocator locator in locators)
            {
#if UNITY_EDITOR
                // Asset Database play mode loads the source assets, there are no bundles to look for
                if (locator.GetType().FullName == "UnityEditor.AddressableAssets.Settings.AddressableAssetSettingsLocator")
                    continue;
#endif
                foreach (object key in locator.Keys)
                {
                    if (!locator.Locate(key, null, out IList<IResourceLocation> locations))
                        continue;
                    for (int i = 0; i < locations.Count; ++i)
                        pending.Push(locations[i]);
                    while (pending.Count > 0)
                    {
                        IResourceLocation location = pending.Pop();
                        if (location == null || !visited.Add(location))
                            continue;
                        if (location.ResourceType == typeof(IAssetBundleResource))
                        {
                            var options = location.Data as AssetBundleRequestOptions;
                            if (identities.Add((location.InternalId, location.ProviderId, options?.Hash ?? string.Empty)))
                            {
                                // Other providers may need their own options and dependencies as they are
                                bool isStandard = options != null && location.ProviderId.StartsWith(typeof(AssetBundleProvider).FullName, StringComparison.Ordinal);
                                bundles.Add(isStandard ? CreateDownloadLocation(location, options, stallTimeout, retryCount) : location);
                            }
                        }
                        if (location.HasDependencies)
                        {
                            for (int i = 0; i < location.Dependencies.Count; ++i)
                                pending.Push(location.Dependencies[i]);
                        }
                    }
                }
            }
            return bundles;
        }

        private static IResourceLocation CreateDownloadLocation(IResourceLocation location, AssetBundleRequestOptions options, int stallTimeout, int retryCount)
        {
            // Copy the options, the ones in the catalog are also used to load the bundle after the download.
            // Going through JSON keeps the options which only newer Addressables versions have.
            var downloadOptions = (AssetBundleRequestOptions)JsonUtility.FromJson(JsonUtility.ToJson(options), options.GetType());
            if (downloadOptions.Timeout <= 0)
                downloadOptions.Timeout = stallTimeout;
            if (downloadOptions.RetryCount <= 0)
                downloadOptions.RetryCount = retryCount;
            // No dependencies: each of them is collected too, and from here they would be downloaded with the catalog's options
            return new ResourceLocationBase(location.PrimaryKey, location.InternalId, location.ProviderId, location.ResourceType)
            {
                Data = downloadOptions,
            };
        }

        private static IResourceLocation CreateDownloadSizeRoot(List<IResourceLocation> bundles)
        {
            // The download size of a location is the size of its dependencies, without its own.
            // This one only has the bundles as dependencies, it must never be loaded.
            return new ResourceLocationBase("download-size", "download-size", "download-size-only", typeof(object), bundles.ToArray());
        }
    }
}
#endif
