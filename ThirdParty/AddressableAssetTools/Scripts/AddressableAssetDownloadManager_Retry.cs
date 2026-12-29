#if !DISABLE_ADDRESSABLES
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Networking;

namespace Insthync.AddressableAssetTools
{
    public enum AddressableAssetDownloadStep
    {
        Initialize,
        UpdateCatalogs,
        DownloadBundles,
        LoadSettings,
    }

    /// <summary>
    /// Thrown when a step cannot be repeated in the running app, so the app must be restarted.
    /// </summary>
    public class AddressableAssetRestartRequiredException : Exception
    {
        public AddressableAssetRestartRequiredException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    public partial class AddressableAssetDownloadManager
    {
        private const float UNATTENDED_RETRY_DELAY = 10f;

        [Header("Failure Handling")]
        [Tooltip("How many times a failed step is repeated before the failure is reported")]
        [Min(0)]
        public int automaticRetryCount = 2;
        [Tooltip("Seconds to wait before each automatic retry")]
        [Min(0f)]
        public float automaticRetryDelay = 2f;
        [Tooltip("Timeout in seconds for the remote config request, 0 = no timeout")]
        [Min(0)]
        public int remoteConfigTimeout = 15;
        [Tooltip("Timeout in seconds for the remote catalog hash request, 0 = no timeout")]
        [Min(0)]
        public int catalogHashTimeout = 15;
        [Tooltip("Timeout in seconds for the whole remote catalog download, 0 = no timeout. It has to be enough for the slowest connection, the hash request already notices a server which does not answer")]
        [Min(0)]
        public int catalogTimeout = 300;
        [Tooltip("Seconds without any download progress before a bundle request fails, used when the group has no timeout, 0 = no timeout")]
        [Min(0)]
        public int bundleStallTimeout = 30;
        [Tooltip("How many times a failed bundle request is repeated, used when the group has no retry count")]
        [Min(0)]
        public int bundleRetryCount = 2;

        private static int s_catalogHashTimeout;
        private static int s_catalogTimeout;
        private bool _retryRequested;

        /// <summary>
        /// Return `TRUE` if the player is able to call `Retry()`, otherwise failed steps are repeated automatically.
        /// </summary>
        protected virtual bool CanRetryManually => false;

        /// <summary>
        /// Repeat the failed step.
        /// </summary>
        public void Retry()
        {
            _retryRequested = true;
        }

        /// <summary>
        /// Called when a step still fails after the automatic retries.
        /// </summary>
        protected virtual void OnStepFailed(AddressableAssetDownloadStep step, Exception exception, bool canRetry)
        {
            OnDepsDownloadError(exception);
        }

        /// <summary>
        /// Called when a step which was reported by `OnStepFailed` is being repeated.
        /// </summary>
        protected virtual void OnStepRetrying(AddressableAssetDownloadStep step)
        {
        }

        /// <summary>
        /// Runs a step the game cannot start without, until it succeeds.
        /// </summary>
        private async UniTask RunStep(AddressableAssetDownloadStep step, Func<UniTask> action, CancellationToken cancellationToken)
        {
            while (true)
            {
                Exception exception = await RunStepWithAutomaticRetries(step, action, cancellationToken);
                if (exception == null)
                    return;

                Debug.LogError($"[Addressables Download] {step} failed: {exception}");
                bool canRetry = !(exception is AddressableAssetRestartRequiredException);
                _retryRequested = false;
                OnStepFailed(step, exception, canRetry);
                if (!canRetry)
                {
                    // Let the process supervisor restart unattended instances, players have to restart the app
                    if (Application.isBatchMode)
                        Application.Quit(1);
                    await UniTask.WaitUntilCanceled(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (CanRetryManually && !Application.isBatchMode)
                    await UniTask.WaitUntil(() => _retryRequested, cancellationToken: cancellationToken);
                else
                    await DelayRetry(UNATTENDED_RETRY_DELAY, cancellationToken);
                OnStepRetrying(step);
            }
        }

        /// <summary>
        /// Runs a step the game can start without. Returns `FALSE` if it still fails after the automatic retries.
        /// </summary>
        private async UniTask<bool> TryRunStep(AddressableAssetDownloadStep step, Func<UniTask> action, CancellationToken cancellationToken)
        {
            Exception exception = await RunStepWithAutomaticRetries(step, action, cancellationToken);
            if (exception == null)
                return true;
            Debug.LogError($"[Addressables Download] {step} failed, going on without it: {exception}");
            return false;
        }

        private async UniTask<Exception> RunStepWithAutomaticRetries(AddressableAssetDownloadStep step, Func<UniTask> action, CancellationToken cancellationToken)
        {
            int retriedCount = 0;
            while (true)
            {
                Exception exception;
                try
                {
                    await action();
                    cancellationToken.ThrowIfCancellationRequested();
                    return null;
                }
                catch (Exception ex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    exception = ex;
                }

                if (exception is AddressableAssetRestartRequiredException || retriedCount >= automaticRetryCount)
                    return exception;
                retriedCount++;
                Debug.LogWarning($"[Addressables Download] {step} failed, retrying ({retriedCount}/{automaticRetryCount}): {exception.Message}");
                await DelayRetry(automaticRetryDelay, cancellationToken);
            }
        }

        private static UniTask DelayRetry(float seconds, CancellationToken cancellationToken)
        {
            return UniTask.Delay(TimeSpan.FromSeconds(seconds), ignoreTimeScale: true, cancellationToken: cancellationToken);
        }

        private void SetupCatalogTimeouts()
        {
            s_catalogHashTimeout = catalogHashTimeout;
            s_catalogTimeout = catalogTimeout;
            Addressables.WebRequestOverride -= ApplyCatalogTimeout;
            Addressables.WebRequestOverride += ApplyCatalogTimeout;
        }

        private static void ApplyCatalogTimeout(UnityWebRequest webRequest)
        {
            // Bundles have their own timeout, which is reset by download progress
            if (webRequest.timeout > 0 || !webRequest.url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return;
            string path = webRequest.url.Split('?')[0];
            if (path.EndsWith(".hash", StringComparison.OrdinalIgnoreCase))
                webRequest.timeout = s_catalogHashTimeout;
            else if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                webRequest.timeout = s_catalogTimeout;
        }
    }
}
#endif
