using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace OpenMMORPG.KitUpdater
{
    /// <summary>Fetches several files at once, off the main thread, while the caller shows progress.</summary>
    public static class KitDownloads
    {
        private const int AtOnce = 8;

        /// <param name="progress">Called on this thread with the number done; returning true cancels.</param>
        /// <returns>False if it was cancelled. The first failure is thrown.</returns>
        public static bool Run<T>(IReadOnlyCollection<T> items, Func<T, CancellationToken, Task> work, Func<int, bool> progress = null)
        {
            int done = 0;
            using (var cancel = new CancellationTokenSource())
            using (var slots = new SemaphoreSlim(AtOnce))
            {
                Task all = Task.Run(() => Task.WhenAll(items.Select(async item =>
                {
                    await slots.WaitAsync(cancel.Token).ConfigureAwait(false);
                    try
                    {
                        await work(item, cancel.Token).ConfigureAwait(false);
                        Interlocked.Increment(ref done);
                    }
                    finally
                    {
                        slots.Release();
                    }
                })));
                while (!all.IsCompleted)
                {
                    if (progress != null && progress(done))
                    {
                        cancel.Cancel();
                        try { all.Wait(); } catch (Exception) { }
                        return false;
                    }
                    Thread.Sleep(20);
                }
                all.GetAwaiter().GetResult(); // rethrows the first failure
            }
            return true;
        }
    }

    /// <summary>
    /// Tries to merge each file the user edited and the release changed, before anything is applied, so the window can say
    /// which merge and which conflict. A file that merges cleanly is set to be merged; the rest stay as the user has them.
    /// The versions a merge was made from are left in a work folder, for a diff tool.
    /// </summary>
    public static class KitMerging
    {
        public const string WorkRoot = "Library/OpenMMORPGUpdater/Merge";
        public const string Original = "original";
        public const string Release = "release";
        /// <summary>The merge with conflict markers, for a file that has conflicts.</summary>
        public const string Conflicts = "conflicts";

        /// <param name="released">A release's files, by its tag.</param>
        /// <param name="target">The files of the release updated to.</param>
        /// <param name="readMine">The user's copy, by project-relative path.</param>
        /// <param name="workFolder">Emptied first. Null leaves nothing on disk.</param>
        /// <returns>False if it was cancelled; the files are then kept as they are.</returns>
        public static bool Prepare(KitUpdatePlan plan, Func<string, IKitFiles> released, IKitFiles target, Func<string, byte[]> readMine,
            string workFolder, Func<int, int, bool> progress = null)
        {
            if (workFolder != null && Directory.Exists(KitPath.Disk(workFolder)))
                Directory.Delete(KitPath.Disk(workFolder), true);
            var mergeable = new List<KitAction>();
            foreach (KitAction action in plan.Of(KitActionKind.EditedByYou).Where(a => a.content))
            {
                action.choice = KitEditChoice.Keep;
                string problem = !KitMerger.CanMerge(action.path) ? "only code and plain text are merged"
                    : action.origin == null ? "you had it before the kit did, so there is no version to merge from"
                    : string.IsNullOrEmpty(action.origin.tag) ? "it is based on a test build, whose files are not published"
                    : null;
                action.merge = problem == null ? null : new KitMergeResult { problem = problem };
                if (problem == null)
                    mergeable.Add(action);
            }

            // One client per release, however many of its files are needed.
            Dictionary<string, IKitFiles> origins = mergeable.Select(a => a.origin.tag).Distinct().ToDictionary(tag => tag, released);
            bool finished = KitDownloads.Run(mergeable, async (action, cancel) =>
            {
                try
                {
                    byte[] original = await Fetch(origins[action.origin.tag], action.origin.path, action.origin.hash, cancel).ConfigureAwait(false);
                    byte[] theirs = await Fetch(target, action.path, plan.target.files[action.guid].hash, cancel).ConfigureAwait(false);
                    byte[] mine = readMine(action.currentPath);
                    action.mergedFrom = KitHash.Of((byte[])mine.Clone());
                    action.merge = KitMerger.Merge(action.path, original, mine, theirs, "yours", plan.target.version);
                    if (workFolder == null)
                        return;
                    Write(workFolder, Original, action.path, original);
                    Write(workFolder, Release, action.path, theirs);
                    if (action.merge.conflicts > 0)
                        Write(workFolder, Conflicts, action.path, action.merge.merged);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException && cancel.IsCancellationRequested))
                {
                    // One file that cannot be fetched only means that file is not merged.
                    action.merge = new KitMergeResult { problem = "could not get the versions to merge: " + ex.Message };
                }
            }, done => progress != null && progress(done, mergeable.Count));

            foreach (KitAction action in mergeable)
            {
                if (!finished)
                    action.merge = new KitMergeResult { problem = "merging was cancelled" };
                else if (action.merge.Clean)
                    action.choice = KitEditChoice.Merge;
            }
            return finished;
        }

        /// <summary>Shows the user's copy beside the release's in the diff tool set in Preferences. Returns why it could not, or null.</summary>
        /// <param name="folder">The work folder, or the copy of it in a backup.</param>
        public static string ShowDiff(string folder, string kitPath, string projectPath, string version)
        {
            string release = Path.GetFullPath(Path.Combine(folder, Release, kitPath));
            string original = Path.GetFullPath(Path.Combine(folder, Original, kitPath));
            if (!File.Exists(release) || !File.Exists(original))
                return "The versions of " + kitPath + " to compare are no longer there.";
            string problem = EditorUtility.InvokeDiffTool("Yours", Path.GetFullPath(projectPath), version, release, "Before your edits", original);
            return string.IsNullOrEmpty(problem) ? null
                : "Unity could not open a diff tool (" + problem.Trim() + "). Choose one in Preferences > External Tools, or compare the files yourself: " + release;
        }

        private static async Task<byte[]> Fetch(IKitFiles files, string path, string hash, CancellationToken cancel)
        {
            byte[] data = await files.FetchAsync(path, cancel).ConfigureAwait(false);
            if (KitHash.Of((byte[])data.Clone()) != hash)
                throw new IOException(path + " does not match its release's manifest");
            return data;
        }

        private static void Write(string folder, string version, string path, byte[] data)
        {
            string to = KitPath.Disk(Path.Combine(folder, version, path));
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.WriteAllBytes(to, data);
        }
    }

    /// <summary>A release's files with some replaced: those of the render pipeline content the installed kit holds.</summary>
    public class OverlaidKitFiles : IKitFiles
    {
        private readonly IKitFiles _files;
        private readonly Dictionary<string, byte[]> _over;

        public OverlaidKitFiles(IKitFiles files, Dictionary<string, byte[]> over)
        {
            _files = files;
            _over = over;
        }

        public Task<byte[]> FetchAsync(string kitRelativePath, CancellationToken cancel)
        {
            return _over.TryGetValue(kitRelativePath, out byte[] bytes)
                ? Task.FromResult((byte[])bytes.Clone())
                : _files.FetchAsync(kitRelativePath, cancel);
        }
    }
}
