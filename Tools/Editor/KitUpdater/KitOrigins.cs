using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;

namespace OpenMMORPG.KitUpdater
{
    /// <summary>The release's version of a file that the user's edited copy started from.</summary>
    public class KitOrigin
    {
        /// <summary>The release's git tag, or null for a test build, whose files cannot be fetched.</summary>
        public string tag;
        /// <summary>Where that release had the file, relative to the kit folder.</summary>
        public string path;
        public string hash;
    }

    /// <summary>An update made earlier, as its backup records it.</summary>
    public class KitPastUpdate
    {
        /// <summary>The manifest of the release it updated from.</summary>
        public KitManifest from;
        /// <summary>The version it updated to.</summary>
        public string to;
        /// <summary>Project-relative paths of the files it changed.</summary>
        public HashSet<string> changed;
    }

    /// <summary>
    /// Which release each edited kit file is based on. It is the installed one, except for a file an update left as the user
    /// had it: that still lacks the changes of the release that was installed then, and merging it from the installed
    /// release's version would take what it lacks for lines the user removed.
    ///
    /// Kept in ProjectSettings, so it is committed with the project and everyone working on it merges the same way. Updates
    /// made before this record existed are worked out from their backups.
    /// </summary>
    public class KitOrigins
    {
        public const string FilePath = "ProjectSettings/OpenMMORPGKitEdits.json";

        private readonly KitManifest _installed;
        private readonly Dictionary<string, KitOrigin> _recorded;
        private readonly List<KitPastUpdate> _past;
        private readonly HashSet<string> _notInBackups;

        /// <param name="recorded">GUID to origin.</param>
        /// <param name="past">Earlier updates, newest first.</param>
        /// <param name="notInBackups">GUIDs whose version in this project is not the one a backed up manifest describes: those of
        /// another render pipeline's content.</param>
        public KitOrigins(KitManifest installed, Dictionary<string, KitOrigin> recorded, IEnumerable<KitPastUpdate> past, IEnumerable<string> notInBackups = null)
        {
            _installed = installed;
            _recorded = recorded;
            _past = past.ToList();
            _notInBackups = new HashSet<string>(notInBackups ?? new string[0]);
        }

        /// <summary>The origin of an edited file of the installed release.</summary>
        public KitOrigin Of(string guid, string projectPath)
        {
            if (_recorded.TryGetValue(guid, out KitOrigin recorded))
                return recorded;
            KitManifest release = _installed;
            KitOrigin origin = Origin(release, guid);
            if (_notInBackups.Contains(guid))
                return origin;
            foreach (KitPastUpdate update in _past)
            {
                // One that was restored, or belongs to a copy of the kit since replaced, does not lead to the installed release.
                if (update.to != release.version)
                    continue;
                if (update.changed.Contains(projectPath) || !update.from.files.ContainsKey(guid))
                    break;
                release = update.from;
                KitOrigin before = Origin(release, guid);
                if (before.hash != origin.hash)
                    origin = before;
            }
            return origin;
        }

        public static KitOrigin Origin(KitManifest release, string guid)
        {
            KitManifestEntry entry = release.files[guid];
            return new KitOrigin { tag = release.tag, path = entry.path, hash = entry.hash };
        }

        /// <summary>The record as it should be once the plan is applied: the files it leaves without the release's changes.</summary>
        public static Dictionary<string, KitOrigin> After(KitUpdatePlan plan, Dictionary<string, KitOrigin> before)
        {
            var after = new Dictionary<string, KitOrigin>();
            foreach (var kv in before)
            {
                if (plan.target.files.ContainsKey(kv.Key) && !plan.actions.Any(a => a.guid == kv.Key && a.content))
                    after[kv.Key] = kv.Value;
            }
            foreach (KitAction action in plan.Of(KitActionKind.EditedByYou).Where(a => a.content && a.choice == KitEditChoice.Keep && a.origin != null))
                after[action.guid] = action.origin;
            return after;
        }

        public static Dictionary<string, KitOrigin> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonConvert.DeserializeObject<Dictionary<string, KitOrigin>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, KitOrigin>();
            }
            catch (JsonException ex)
            {
                // Guessing instead could merge a file from the wrong version.
                throw new IOException(FilePath + " is damaged: " + ex.Message + " Restore it from version control, or delete it.", ex);
            }
            return new Dictionary<string, KitOrigin>();
        }

        public static void Save(Dictionary<string, KitOrigin> origins)
        {
            if (origins.Count == 0)
            {
                File.Delete(FilePath);
                return;
            }
            // Sorted, so a commit shows only what changed.
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(new SortedDictionary<string, KitOrigin>(origins, StringComparer.Ordinal), Formatting.Indented) + "\n");
        }
    }
}
