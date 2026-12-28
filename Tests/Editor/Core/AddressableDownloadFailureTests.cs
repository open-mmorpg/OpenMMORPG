#if !DISABLE_ADDRESSABLES
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using Insthync.AddressableAssetTools;
using MultiplayerARPG;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// What the Addressables download at the start of the game does when the server cannot be reached. These only
    /// compile without DISABLE_ADDRESSABLES, which the kit's settings define.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class AddressableDownloadFailureTests : KitTestFixture
    {
        private const string ConfigFileName = "OpenMMORPG.Tests.cachedAddressableConfig.json";

        private CancellationTokenSource _cancellation;

        [SetUp]
        public void SetUp()
        {
            _cancellation = new CancellationTokenSource();
        }

        [TearDown]
        public void TearDown()
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
            File.Delete(Path.Combine(Application.persistentDataPath, ConfigFileName));
        }

        private T Manager<T>() where T : AddressableAssetDownloadManager
        {
            T manager = Objects.NewGameObject(typeof(T).Name).AddComponent<T>();
            manager.cachedClientConfigFileName = ConfigFileName;
            manager.automaticRetryDelay = 0f;
            return manager;
        }

        private UniTask RunStep(AddressableAssetDownloadManager manager, Func<UniTask> action)
        {
            return (UniTask)TestReflection.Invoke(manager, "RunStep", AddressableAssetDownloadStep.DownloadBundles, action, _cancellation.Token);
        }

        [Test]
        public void ThereIsNoConfigBeforeOneIsRead()
        {
            // An empty one, which Unity makes for a serialized field, hides that none was read
            Assert.That(Manager<AddressableAssetDownloadManager>()._remoteConfig, Is.Null);
        }

        [UnityTest]
        public IEnumerator TheCachedConfigIsUsedWhenTheServerDoesNotAnswer() => UniTask.ToCoroutine(async () =>
        {
            AddressableAssetDownloadManager manager = Manager<AddressableAssetDownloadManager>();
            manager.remoteConfigUrl = "http://127.0.0.1:1/config.json";
            File.WriteAllText(manager.CachedClientConfigPath, "{\"catalogUrls\":[\"http://cached/catalog.bin\"]}");

            LogAssert.Expect(LogType.Error, new Regex("Not found addressable remote config"));
            await (UniTask)TestReflection.Invoke(manager, "LoadRemoteConfig", _cancellation.Token);

            Assert.That(manager._remoteConfig?.catalogUrls, Is.EqualTo(new[] { "http://cached/catalog.bin" }));
        });

        [UnityTest]
        public IEnumerator AFailedStepIsRepeatedBeforeItIsReported() => UniTask.ToCoroutine(async () =>
        {
            AddressableAssetDownloadManager manager = Manager<AddressableAssetDownloadManager>();
            int reported = 0;
            manager.onDepsDownloadError += _ => reported++;
            int tries = 0;

            await RunStep(manager, () => ++tries < 3 ? throw new Exception("Offline") : UniTask.CompletedTask);

            Assert.That(tries, Is.EqualTo(3));
            Assert.That(reported, Is.Zero);
        });

        [UnityTest]
        public IEnumerator AStepTheGameCanStartWithoutGivesUp() => UniTask.ToCoroutine(async () =>
        {
            AddressableAssetDownloadManager manager = Manager<AddressableAssetDownloadManager>();
            int tries = 0;
            Func<UniTask> action = () =>
            {
                tries++;
                throw new Exception("Offline");
            };

            LogAssert.Expect(LogType.Error, new Regex("UpdateCatalogs failed, going on without it"));
            bool succeeded = await (UniTask<bool>)TestReflection.Invoke(manager, "TryRunStep", AddressableAssetDownloadStep.UpdateCatalogs, action, _cancellation.Token);

            Assert.That(succeeded, Is.False);
            Assert.That(tries, Is.EqualTo(1 + manager.automaticRetryCount));
        });

        [UnityTest]
        public IEnumerator AFailedDownloadShowsAMessageAndTheRetryButton([Values] bool canRetry) => UniTask.ToCoroutine(async () =>
        {
            UIAddressableAssetDownloadManager manager = Manager<UIAddressableAssetDownloadManager>();
            manager.uiTextStatus = Objects.NewGameObject("Status").AddComponent<TextWrapper>();
            manager.uiTextStatus.gameObject.SetActive(false);
            manager.buttonRetry = Objects.NewGameObject("Retry").AddComponent<Button>();
            TestReflection.Invoke(manager, "Awake");
            Assert.That(manager.buttonRetry.gameObject.activeSelf, Is.False);
            bool reported = false;
            manager.onDepsDownloadError += _ => reported = true;

            LogAssert.Expect(LogType.Error, new Regex("DownloadBundles failed"));
            RunStep(manager, () => throw (canRetry ? new Exception("Offline") : new AddressableAssetRestartRequiredException("Broken", null))).Forget();
            await UniTask.WaitUntil(() => reported, cancellationToken: _cancellation.Token);

            Assert.That(manager.uiTextStatus.gameObject.activeSelf, Is.True);
            Assert.That(manager.uiTextStatus.text, Is.EqualTo((canRetry ? manager.msgFailed : manager.msgFailedRestartRequired).defaultText));
            Assert.That(manager.buttonRetry.gameObject.activeSelf, Is.EqualTo(canRetry));
        });

        [Test]
        public void BundlesWithoutATimeoutGetOne()
        {
            var shared = Bundle("shared", new AssetBundleRequestOptions() { Hash = "1", BundleName = "shared", BundleSize = 10 });
            var own = Bundle("own", new AssetBundleRequestOptions() { Hash = "2", Timeout = 5, RetryCount = 1 }, shared);
            var map = new ResourceLocationMap("test");
            map.Add("a", new ResourceLocationBase("a", "a", typeof(BundledAssetProvider).FullName, typeof(GameObject), own, shared));
            map.Add("b", new ResourceLocationBase("b", "b", typeof(BundledAssetProvider).FullName, typeof(GameObject), shared));

            var bundles = (List<IResourceLocation>)TestReflection.InvokeStatic(typeof(AddressableAssetDownloadManager), "CollectDownloadBundles",
                new IResourceLocator[] { map }, 30, 2);

            Assert.That(bundles.Select(b => b.InternalId), Is.EquivalentTo(new[] { "shared", "own" }), "each bundle once");
            var sharedOptions = (AssetBundleRequestOptions)bundles.Single(b => b.InternalId == "shared").Data;
            Assert.That((sharedOptions.Timeout, sharedOptions.RetryCount), Is.EqualTo((30, 2)));
            Assert.That((sharedOptions.Hash, sharedOptions.BundleName, sharedOptions.BundleSize), Is.EqualTo(("1", "shared", 10L)), "the rest is kept");
            var ownOptions = (AssetBundleRequestOptions)bundles.Single(b => b.InternalId == "own").Data;
            Assert.That((ownOptions.Timeout, ownOptions.RetryCount), Is.EqualTo((5, 1)), "the group's own are kept");
            Assert.That(((AssetBundleRequestOptions)shared.Data).Timeout, Is.Zero, "the catalog is not changed");
            Assert.That(bundles.Any(b => b.HasDependencies), Is.False, "the catalog's bundles, without a timeout, are not downloaded too");
        }

        private static ResourceLocationBase Bundle(string id, AssetBundleRequestOptions options, params IResourceLocation[] dependencies)
        {
            return new ResourceLocationBase(id, id, typeof(AssetBundleProvider).FullName, typeof(IAssetBundleResource), dependencies) { Data = options };
        }
    }
}
#endif
