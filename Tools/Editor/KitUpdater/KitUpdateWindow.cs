using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace OpenMMORPG.KitUpdater
{
    /// <summary>
    /// Tools &gt; Open MMORPG &gt; Update &gt; Check for Updates. Finds the kit's releases on GitHub (or takes a kit folder),
    /// shows what updating would do to each file, and applies it. A kit file the user edited gets the release's changes merged
    /// in when the two do not conflict, and is otherwise kept unless they choose to overwrite it. Everything changed is backed
    /// up first, and the last update can be restored from here. It also lists the installed addons that need updating with it.
    /// </summary>
    public class KitUpdateWindow : EditorWindow
    {
        private static readonly KitActionKind[] Groups =
        {
            KitActionKind.EditedByYou, KitActionKind.Update, KitActionKind.Add, KitActionKind.Delete,
            KitActionKind.KeptDeleted, KitActionKind.PathTaken, KitActionKind.OptedOut,
        };

        [NonSerialized] private KitManifest _installed;
        [NonSerialized] private string _kitRoot;
        [NonSerialized] private string _problem;
        [NonSerialized] private List<KitRelease> _releases;
        [NonSerialized] private string _error;
        [NonSerialized] private IKitSource _source;
        [NonSerialized] private KitUpdatePlan _plan;
        /// <summary>The project's addons; null when the catalogue could not be read, with the reason in <see cref="_addonsError"/>.</summary>
        [NonSerialized] private List<KitAddon> _addons;
        [NonSerialized] private string _addonsError;
        private int _release;
        private Vector2 _scroll;
        private readonly HashSet<KitActionKind> _open = new HashSet<KitActionKind> { KitActionKind.EditedByYou };

        public const string MenuPath = KitInstall.MenuRoot + "Check for Updates...";

        [MenuItem(MenuPath, false, 99)]
        public static void Open()
        {
            var window = GetWindow<KitUpdateWindow>(false, "Update Open MMORPG", true);
            window.minSize = new Vector2(600f, 420f);
            window.Reload();
        }

        internal static void RepaintIfOpen()
        {
            foreach (KitUpdateWindow window in Resources.FindObjectsOfTypeAll<KitUpdateWindow>())
                window.Repaint();
        }

        private void OnEnable()
        {
            Reload();
        }

        private void Reload()
        {
            _installed = KitInstall.Load(out _kitRoot, out _problem);
            Repaint();
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawLastUpdate();
            if (_problem != null)
            {
                EditorGUILayout.HelpBox(_problem, MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }
            EditorGUILayout.LabelField("Installed: Open MMORPG " + _installed.version + (_installed.tag == null ? " (test build)" : ""), EditorStyles.boldLabel);
            if (!KitUpdateCheck.Asked && _installed.tag != null)
                DrawCheckQuestion();
            string newer = KitUpdateCheck.NewerThan(_installed.version);
            if (newer != null && _plan == null)
                EditorGUILayout.HelpBox(newer + " is out. Check GitHub for Releases, then Compare, to see what it changes before anything is touched.", MessageType.Info);
            EditorGUILayout.Space(4f);
            DrawSource();
            if (_error != null)
                EditorGUILayout.HelpBox(_error, MessageType.Warning);
            if (_plan != null)
                DrawPlan();
            DrawCheckSetting();
            EditorGUILayout.EndScrollView();
        }

        /// <summary>Asked once per project, until answered: the daily check is opt-in.</summary>
        private void DrawCheckQuestion()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Check GitHub once a day for a new release of the kit? When the editor starts, it reads the " +
                                           "public release list and, if a newer version is out, says so in the Console. It never " +
                                           "downloads anything by itself and sends nothing about you or your project.",
                    EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Check Daily", GUILayout.Width(110f)))
                    {
                        KitUpdateCheck.Enabled = true;
                        KitUpdateCheck.CheckNow();
                    }
                    if (GUILayout.Button("No Thanks", GUILayout.Width(110f)))
                        KitUpdateCheck.Enabled = false;
                    GUILayout.FlexibleSpace();
                }
            }
            EditorGUILayout.Space(4f);
        }

        private void DrawCheckSetting()
        {
            EditorGUILayout.Space(10f);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool on = EditorGUILayout.ToggleLeft(new GUIContent("Check for a new release once a day",
                    "When the editor starts, ask GitHub's public release list whether a newer kit is out, at most once a day. " +
                    "A newer one is mentioned in the Console and ticks this window's menu item; nothing is downloaded."),
                    KitUpdateCheck.Enabled, GUILayout.Width(250f));
                if (on != KitUpdateCheck.Enabled)
                    KitUpdateCheck.Enabled = on;
                KitUpdateCheck.Result last = KitUpdateCheck.Last();
                GUILayout.Label(last == null ? "Not checked yet."
                    : "Last checked " + last.Checked.ToLocalTime().ToString("g") + (last.error != null ? ", which failed: " + last.error : "."),
                    EditorStyles.miniLabel);
            }
        }

        // ------------------------------------------------------------------------------------------------- last update

        private void DrawLastUpdate()
        {
            KitUpdater.State state = KitUpdater.LoadState();
            if (state == null || state.stage == "seen" || string.IsNullOrEmpty(state.message))
                return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(state.message, EditorStyles.wordWrappedLabel);
                if (state.stage == "applying")
                    EditorGUILayout.LabelField("Waiting for Unity to import and compile it.", EditorStyles.wordWrappedMiniLabel);
                if (state.stage == "done" && state.merged.Count > 0)
                    EditorGUILayout.LabelField(state.merged.Count + " kit file(s) you had edited now have both your edits and the release's changes. " +
                                               "Your copies from before are in the backup.", EditorStyles.wordWrappedMiniLabel);
                if (state.stage == "done" && state.kept.Count > 0)
                {
                    EditorGUILayout.LabelField(state.kept.Count + " kit file(s) you had edited were left as they were. " +
                                               "Their upstream changes are not in your copy:", EditorStyles.wordWrappedMiniLabel);
                    foreach (string path in state.kept.Take(50))
                        EditorGUILayout.LabelField("    " + path, EditorStyles.miniLabel);
                    if (state.kept.Count > 50)
                        EditorGUILayout.LabelField("    and " + (state.kept.Count - 50) + " more", EditorStyles.miniLabel);
                }
                if ((state.stage == "done" || state.stage == "failed") && state.unmerged.Count > 0)
                    DrawUnmerged(state);
                if (state.stage == "failed" && state.brokenAddons.Count + state.outdatedAddons.Count > 0 && GUILayout.Button("Open Addon Manager", GUILayout.Width(170f)))
                    EditorApplication.ExecuteMenuItem(KitAddonCatalog.ManagerMenu);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (state.compareUrl != null && state.stage != "restored" && GUILayout.Button("What Changed Upstream", GUILayout.Width(170f)))
                        Application.OpenURL(state.compareUrl);
                    bool backup = !string.IsNullOrEmpty(state.backup) && Directory.Exists(state.backup);
                    using (new EditorGUI.DisabledScope(!backup || state.stage == "restored" || state.stage == "applying"))
                    {
                        if (GUILayout.Button("Restore " + state.from, GUILayout.Width(130f)) &&
                            EditorUtility.DisplayDialog("Update Open MMORPG", "Put the kit back as it was before the update to " + state.to + "?\n\n" +
                                                        "Changes you made to kit files since the update are lost.", "Restore", "Cancel"))
                        {
                            KitUpdater.Restore(state.backup);
                            _plan = null;
                            Reload();
                            GUIUtility.ExitGUI();
                        }
                    }
                    using (new EditorGUI.DisabledScope(!backup))
                    {
                        if (GUILayout.Button("Show Backup", GUILayout.Width(110f)))
                            EditorUtility.RevealInFinder(state.backup);
                    }
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(state.stage == "applying"))
                    {
                        if (GUILayout.Button("Dismiss", GUILayout.Width(80f)))
                            KitUpdater.Dismiss();
                    }
                }
            }
            EditorGUILayout.Space(6f);
        }

        /// <summary>The files whose edits conflict with the release's changes, to merge by hand.</summary>
        private void DrawUnmerged(KitUpdater.State state)
        {
            EditorGUILayout.LabelField("Merge these by hand to get the release's changes too. Until you press Merged, the next update compares them with " +
                                       "the version you started from:", EditorStyles.wordWrappedMiniLabel);
            foreach (KitUpdater.Unmerged file in state.unmerged.Take(50).ToList())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Compare", EditorStyles.miniButtonLeft, GUILayout.Width(70f)))
                        _error = KitMerging.ShowDiff(state.backup + "/" + KitUpdater.MergeFolder, file.kitPath, file.path, state.to);
                    if (GUILayout.Button(new GUIContent("Merged", "You have put the release's changes into this file."), EditorStyles.miniButtonRight, GUILayout.Width(70f)))
                    {
                        KitUpdater.MarkMerged(file);
                        _plan = null;
                    }
                    EditorGUILayout.LabelField(file.path, EditorStyles.miniLabel);
                }
            }
            if (state.unmerged.Count > 50)
                EditorGUILayout.LabelField("    and " + (state.unmerged.Count - 50) + " more", EditorStyles.miniLabel);
        }

        // ------------------------------------------------------------------------------------------------------ source

        private void DrawSource()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (_releases == null)
                {
                    if (GUILayout.Button("Check GitHub for Releases", GUILayout.Width(200f)))
                        LoadReleases();
                }
                else if (_releases.Count == 0)
                {
                    GUILayout.Label("No release on GitHub carries a kit manifest yet.");
                }
                else
                {
                    string latest = LatestTag();
                    string[] labels = _releases.Select(r => r.tag + (r.tag == latest ? " (latest)" : "") + (r.prerelease ? " (pre-release)" : "") +
                                                            (r.tag == _installed.tag ? " (installed)" : "")).ToArray();
                    _release = EditorGUILayout.Popup(Mathf.Clamp(_release, 0, labels.Length - 1), labels, GUILayout.Width(220f));
                    if (GUILayout.Button("Compare", GUILayout.Width(90f)))
                        Compare(() => new GitHubKitSource(_releases[_release].tag));
                }
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Use a Folder...", "A kit folder holding a kit-manifest.json, such as a checkout after a build with --manifest-out."), GUILayout.Width(120f)))
                {
                    string folder = EditorUtility.OpenFolderPanel("Kit folder with kit-manifest.json", "", "");
                    if (!string.IsNullOrEmpty(folder))
                        Compare(() => new FolderKitSource(folder));
                }
            }
        }

        private void LoadReleases()
        {
            _error = null;
            try
            {
                EditorUtility.DisplayProgressBar("Update Open MMORPG", "Asking GitHub for releases", 0.5f);
                _releases = GitHubKitSource.ListReleases();
                // Start on the update the background check announced, else the latest release, rather than on a
                // pre-release that is still being checked.
                string start = KitUpdateCheck.NewerThan(_installed.version) ?? LatestTag();
                _release = Math.Max(0, _releases.FindIndex(r => r.tag == start));
            }
            catch (Exception ex)
            {
                _error = ex.Message;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>The newest release that is not a pre-release, the one GitHub shows as latest; null if there is none.</summary>
        private string LatestTag()
        {
            return _releases.Where(r => !r.prerelease).Select(r => r.tag).FirstOrDefault();
        }

        private void Compare(Func<IKitSource> open)
        {
            _error = null;
            _plan = null;
            var project = new AssetDatabaseKitProject();
            try
            {
                EditorUtility.DisplayProgressBar("Update Open MMORPG", "Getting the release's manifest", 0f);
                _source = open();
                KitManifest installed = _installed;
                // A kit switched to another pipeline's content updates to the target release's version of that content
                KitPipelineContent pipeline = KitPipeline.Installed(_installed, _kitRoot, project);
                if (pipeline != null)
                {
                    EditorUtility.DisplayProgressBar("Update Open MMORPG", "Getting the release's " + pipeline.id.ToUpperInvariant() + " content", 0f);
                    installed = pipeline.Apply(_installed);
                    _source = new PipelineKitSource(_source, KitPipeline.InTarget(_source, pipeline.id));
                }
                var origins = new KitOrigins(installed, KitOrigins.Load(), KitUpdater.PastUpdates(), pipeline == null ? null : pipeline.files.Keys);
                KitUpdatePlan plan = KitUpdatePlan.Make(installed, _source.Manifest, _kitRoot, project,
                    p => EditorUtility.DisplayCancelableProgressBar("Update Open MMORPG", "Comparing the kit with " + _source.Manifest.version, p), origins);
                if (plan == null)
                    return;
                KitMerging.Prepare(plan, tag => pipeline != null && tag == installed.tag
                        ? new OverlaidKitFiles(GitHubKitSource.FilesOf(tag), pipeline.data)
                        : GitHubKitSource.FilesOf(tag),
                    _source, path => System.IO.File.ReadAllBytes(KitPath.Disk(path)), KitMerging.WorkRoot,
                    (done, of) => EditorUtility.DisplayCancelableProgressBar("Update Open MMORPG",
                        "Merging the files you edited: " + done + " of " + of, of == 0 ? 1f : (float)done / of));
                _plan = plan;
                FindAddons();
            }
            catch (Exception ex)
            {
                _error = ex.Message;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                project.SaveCache();
            }
        }

        private void FindAddons()
        {
            _addons = null;
            _addonsError = null;
            EditorUtility.DisplayProgressBar("Update Open MMORPG", "Checking your addons", 0.9f);
            try
            {
                _addons = KitAddonCatalog.Installed();
            }
            catch (Exception ex)
            {
                // The kit can be updated without knowing.
                _addonsError = ex.Message;
            }
        }

        // -------------------------------------------------------------------------------------------------------- plan

        private void DrawPlan()
        {
            EditorGUILayout.Space(6f);
            KitManifest target = _plan.target;
            EditorGUILayout.LabelField(_installed.version + "  →  " + target.version + "   (" + _source.Description + ")", EditorStyles.boldLabel);

            List<KitAction> applying = _plan.actions.Where(a => a.Applies).ToList();
            if (applying.Count == 0 && _plan.Of(KitActionKind.EditedByYou).Count() == 0)
            {
                EditorGUILayout.HelpBox("Nothing to update: the kit already matches " + target.version + ".", MessageType.Info);
                return;
            }

            string blocker = KitUpdater.Blocker(_plan);
            if (blocker != null)
                EditorGUILayout.HelpBox(blocker, MessageType.Warning);
            string notice = KitUpdater.Notice();
            if (notice != null)
                EditorGUILayout.HelpBox(notice, MessageType.Info);
            EditorGUILayout.LabelField(applying.Count + " file(s) change, " + Megabytes(_plan.DownloadSize) + " to download. " +
                                       "Everything changed is backed up to " + KitUpdater.BackupRoot + " beside Assets first.",
                EditorStyles.wordWrappedMiniLabel);
            DrawUnmetPackages();
            DrawAddons();

            foreach (KitActionKind kind in Groups)
                DrawGroup(kind);

            EditorGUILayout.Space(8f);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(blocker != null || !_plan.actions.Any(a => a.Applies)))
                {
                    if (GUILayout.Button("Update to " + target.version, GUILayout.Width(160f), GUILayout.Height(26f)) &&
                        EditorUtility.DisplayDialog("Update Open MMORPG", "Update the kit from " + _installed.version + " to " + target.version + "?\n\n" +
                                                    Overwrites() + "Every file it changes is backed up first.", "Update", "Cancel"))
                    {
                        if (KitUpdater.Apply(_plan, _source, _addons))
                            _plan = null;
                        Reload();
                        GUIUtility.ExitGUI();
                    }
                }
            }
        }

        /// <summary>Packages the release needs at a version the project lacks. The user adds them; the kit never does.</summary>
        private void DrawUnmetPackages()
        {
            Dictionary<string, string> project = KitUpdater.ProjectPackages();
            Dictionary<string, string> unmet = _plan.UnmetPackages(project);
            if (unmet.Count == 0)
                return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Add or upgrade these in Package Manager, then come back:", EditorStyles.boldLabel);
                foreach (var need in unmet)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string have = project.TryGetValue(need.Key, out string v) ? "you have " + v : "not in the project";
                        EditorGUILayout.LabelField(need.Key + " " + need.Value + " or newer  (" + have + ")", EditorStyles.miniLabel);
                        if (GUILayout.Button("Open Package Manager", EditorStyles.miniButton, GUILayout.Width(150f)))
                            UnityEditor.PackageManager.UI.Window.Open(need.Key);
                    }
                }
            }
        }

        /// <summary>The addons in the project that have a newer version, which the updated kit may need.</summary>
        private void DrawAddons()
        {
            if (_addonsError != null)
                EditorGUILayout.HelpBox("Could not check whether your addons need updating too: " + _addonsError, MessageType.Info);
            List<KitAddon> outdated = _addons == null ? new List<KitAddon>() : _addons.Where(a => a.Outdated).ToList();
            if (outdated.Count == 0)
                return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Addons to update after the kit", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Your versions of these may not compile with " + _plan.target.version + ". If the project has errors after the " +
                                           "update, keep the new kit and update these in the Addon Manager. Updating an addon replaces its folder, so save " +
                                           "any changes you made in there first.", EditorStyles.wordWrappedMiniLabel);
                foreach (KitAddon addon in outdated)
                {
                    string have = string.IsNullOrEmpty(addon.installedVersion) ? "unknown version" : addon.installedVersion;
                    bool tooNew = addon.requires.kit != null && KitVersion.Compare(_plan.target.version, addon.requires.kit) < 0;
                    EditorGUILayout.LabelField("    " + addon.name + "  " + have + "  →  " + addon.version +
                                               (tooNew ? "  (needs Open MMORPG " + addon.requires.kit + ", newer than this update)" : ""), EditorStyles.miniLabel);
                }
                if (GUILayout.Button("Open Addon Manager", GUILayout.Width(170f)))
                    EditorApplication.ExecuteMenuItem(KitAddonCatalog.ManagerMenu);
            }
        }

        private string Overwrites()
        {
            int kept = _plan.Of(KitActionKind.EditedByYou).Count(a => a.choice == KitEditChoice.Keep);
            int merged = _plan.Of(KitActionKind.EditedByYou).Count(a => a.choice == KitEditChoice.Merge);
            int lost = _plan.Of(KitActionKind.EditedByYou).Count(a => a.choice == KitEditChoice.Overwrite);
            return (merged > 0 ? merged + " file(s) you edited get the release's changes merged in. " : "") +
                   (kept > 0 ? kept + " file(s) you edited are kept without the release's changes, so the kit may not compile until you merge them by hand. " : "") +
                   (lost > 0 ? lost + " file(s) you edited are overwritten. " : "");
        }

        private void DrawGroup(KitActionKind kind)
        {
            List<KitAction> actions = _plan.Of(kind).ToList();
            if (actions.Count == 0)
                return;
            bool open = _open.Contains(kind);
            bool now = EditorGUILayout.Foldout(open, Title(kind) + " (" + actions.Count + ")", true);
            if (now != open)
            {
                if (now) _open.Add(kind); else _open.Remove(kind);
            }
            if (!now)
                return;
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField(Explain(kind), EditorStyles.wordWrappedMiniLabel);
            if (kind == KitActionKind.EditedByYou)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUI.indentLevel * 15f);
                    if (GUILayout.Button("Merge What Merges", EditorStyles.miniButtonLeft, GUILayout.Width(130f)))
                        actions.ForEach(a => a.choice = CanMerge(a) ? KitEditChoice.Merge : KitEditChoice.Keep);
                    if (GUILayout.Button("Keep All Mine", EditorStyles.miniButtonMid, GUILayout.Width(100f)))
                        actions.ForEach(a => a.choice = KitEditChoice.Keep);
                    if (GUILayout.Button("Overwrite All", EditorStyles.miniButtonRight, GUILayout.Width(100f)))
                        actions.ForEach(a => a.choice = KitEditChoice.Overwrite);
                }
            }
            foreach (KitAction action in actions.Take(500))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (kind == KitActionKind.EditedByYou)
                        DrawChoice(action);
                    EditorGUILayout.LabelField(Describe(action), EditorStyles.miniLabel);
                }
                Rect row = GUILayoutUtility.GetLastRect();
                if (kind == KitActionKind.EditedByYou)
                    row.xMin += 100f; // past the Compare button too
                string at = action.currentPath ?? action.targetPath;
                if (at != null && Event.current.type == EventType.MouseDown && Event.current.mousePosition.x > row.x + 120f && row.Contains(Event.current.mousePosition))
                {
                    UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(at);
                    if (asset != null)
                    {
                        Selection.activeObject = asset;
                        EditorGUIUtility.PingObject(asset);
                    }
                    Event.current.Use();
                }
            }
            if (actions.Count > 500)
                EditorGUILayout.LabelField("and " + (actions.Count - 500) + " more", EditorStyles.miniLabel);
            EditorGUI.indentLevel--;
        }

        private static bool CanMerge(KitAction action)
        {
            return action.merge != null && action.merge.Clean;
        }

        private void DrawChoice(KitAction action)
        {
            bool merges = CanMerge(action);
            string[] labels = merges ? new[] { "Merge", "Keep Mine", "Overwrite" } : new[] { "Keep Mine", "Overwrite" };
            KitEditChoice[] choices = merges ? new[] { KitEditChoice.Merge, KitEditChoice.Keep, KitEditChoice.Overwrite }
                : new[] { KitEditChoice.Keep, KitEditChoice.Overwrite };
            action.choice = choices[EditorGUILayout.Popup(Math.Max(0, Array.IndexOf(choices, action.choice)), labels, GUILayout.Width(110f))];
            using (new EditorGUI.DisabledScope(action.merge == null || action.merge.merged == null))
            {
                if (GUILayout.Button(new GUIContent("Compare", "Your copy beside the release's, in the diff tool set in Preferences > External Tools."),
                        EditorStyles.miniButton, GUILayout.Width(70f)))
                    _error = KitMerging.ShowDiff(KitMerging.WorkRoot, action.path, action.currentPath, _plan.target.version);
            }
        }

        private static string Title(KitActionKind kind)
        {
            switch (kind)
            {
                case KitActionKind.EditedByYou: return "Edited by you";
                case KitActionKind.Update: return "Update";
                case KitActionKind.Add: return "Add";
                case KitActionKind.Delete: return "Delete";
                case KitActionKind.KeptDeleted: return "Kept: removed upstream, edited by you";
                case KitActionKind.PathTaken: return "Skipped: a file of yours is in the way";
                default: return "Skipped: inside a kit folder you deleted";
            }
        }

        private static string Explain(KitActionKind kind)
        {
            switch (kind)
            {
                case KitActionKind.EditedByYou: return "Changed upstream and by you. Merge writes both sets of changes; it is offered where they do not conflict. Keep Mine " +
                                                      "leaves your copy without the release's changes, and the summary afterwards lists those.";
                case KitActionKind.Update: return "Changed upstream, untouched by you. Overwritten, or moved where the new release has it.";
                case KitActionKind.Add: return "New in this release.";
                case KitActionKind.Delete: return "Removed upstream, untouched by you. A folder goes only if nothing of yours is left in it.";
                case KitActionKind.KeptDeleted: return "The new release no longer has these, but you edited them, so they stay.";
                case KitActionKind.PathTaken: return "New in this release, but a file of yours already has the path. Move yours to get the kit's.";
                default: return "You deleted the folder these would go into, so it stays deleted.";
            }
        }

        private static string Describe(KitAction action)
        {
            string text = action.currentPath ?? action.targetPath ?? action.path;
            if (action.Moves)
                text += "  →  " + action.targetPath;
            else if (action.currentPath == null && action.targetPath == null)
                text = action.path;
            if (action.kind == KitActionKind.Update && !action.content && !action.meta && action.Moves)
                text += "  (moved)";
            else if (action.kind == KitActionKind.Update && !action.content && action.meta)
                text += "  (import settings)";
            if (action.kind == KitActionKind.EditedByYou && action.merge != null)
                text += action.merge.problem != null ? "  (not merged: " + action.merge.problem + ")"
                    : action.merge.conflicts > 0 ? "  (" + action.merge.conflicts + (action.merge.conflicts == 1 ? " conflict)" : " conflicts)")
                    : "";
            return text + (action.folder ? "/" : "");
        }

        private static string Megabytes(long bytes)
        {
            return bytes < 100 * 1024 ? (bytes / 1024f).ToString("0") + " KB" : (bytes / 1048576f).ToString("0.0") + " MB";
        }
    }
}
