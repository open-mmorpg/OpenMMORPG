using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace OpenMMORPG.Setup
{
    /// <summary>
    /// `Tools > Open MMORPG > Create Blank Project` makes the least a new game needs in a folder of its own: an empty
    /// map, one placeholder character, a title screen and a few windows, all set up to run in singleplayer, on a LAN and as
    /// an MMO. The MMO version has an init and a home scene of its own, and needs a map server (<see cref="MapServerBuilder"/>).
    ///
    /// The game is packed in Tools/Install/OpenMMORPG_BlankProject.zip, made from Tools~/BlankProject. Each one that is
    /// made gets new GUIDs and scene names of its own, so several can live in one project, and none of them uses the
    /// Demo folder. A folder that is already there is never written to.
    /// </summary>
    public static class BlankProjectCreator
    {
        internal const string ArchiveName = "OpenMMORPG_BlankProject";
        private const string MenuPath = "Tools/Open MMORPG/Create Blank Project";
        private const string WindowTitle = "Create Blank Project";
        private const string BaseName = "MyGame";
        // What stands in the archive where the game's name goes: in file and scene names, and in texts.
        internal const string NameToken = "BLANKNAME";
        internal const string TitleToken = "BLANKTITLE";
        internal const string MmoInitScene = "InitMMO";
        internal static readonly string[] SceneNames = { "Init", "Home", MmoInitScene, "HomeMMO", "Map" };

        private static readonly string[] StandardShaders = { "Standard", "Universal Render Pipeline/Lit", "HDRP/Lit", "Hidden/InternalErrorShader" };

        private static readonly Regex GuidPattern = new Regex("(?<![0-9a-f])[0-9a-f]{32}(?![0-9a-f])", RegexOptions.Compiled);

        [MenuItem(MenuPath, false, -2000)]
        private static void CreateFromMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            string folder;
            try
            {
                folder = Create();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog(WindowTitle, "The blank project could not be made:\n\n" + ex.Message + "\n\nThe console has the details.", "OK");
                return;
            }

            string made = "Your game is in " + folder + ", and its first scene is open. ";
            string missing = ProjectSettingsCheck.Describe();
            if (missing.Length == 0)
            {
                EditorUtility.DisplayDialog(WindowTitle, made + "Press Play to try it.\n\nFor the MMO version, open " + Path.GetFileName(folder) + MmoInitScene + " beside it.", "OK");
                return;
            }
            if (EditorUtility.DisplayDialog(WindowTitle,
                    made + "\n\nIt needs the kit's tags and layers before you press Play. " + missing + "\n\n" +
                    "Import the kit's project settings now? You see which files that replaces first.",
                    "Import Settings", "Later"))
                ProjectSettingsInstaller.Import(true);
        }

        [MenuItem(MenuPath, true)]
        private static bool CanCreate()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling;
        }

        /// <summary>
        /// Makes a blank project in a new folder, adds its scenes to the scene list and opens the first one, without
        /// asking anything. Returns the folder.
        /// </summary>
        public static string Create()
        {
            string archive = FindArchive();
            if (archive == null)
                throw new FileNotFoundException(ArchiveName + ".zip is missing. It normally sits in the kit's Tools/Install folder. Reimport the kit.");
            string name = FreeName();
            string folder = "Assets/" + name;
            string[] scenes = SceneNames.Select(s => folder + "/Scenes/" + name + s + ".unity").ToArray();
            try
            {
                Unpack(archive, folder, name);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                MatchRenderPipeline(folder + "/Art/Materials");
                if (GraphicsSettings.currentRenderPipeline != null && GraphicsSettings.currentRenderPipeline.GetType().Name == "HDRenderPipelineAsset")
                    LightForHdrp(folder, scenes);
            }
            catch
            {
                // Half a game is of no use. The folder is new, so nothing of the user's is in it.
                AssetDatabase.DeleteAsset(folder);
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
                throw;
            }

            AddToSceneLists(scenes);
            AssetDatabase.SaveAssets();
            EditorSceneManager.OpenScene(scenes[0]);
            EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenes[0]));
            Debug.Log("[Open MMORPG] Made a blank project in " + folder + " and added its scenes to the scene list. Press Play in " + name + "Init to try it, or in " + name + MmoInitScene + " for the MMO version.");
            return folder;
        }

        /// <summary>By name rather than a fixed path, so it still works when the kit folder has been moved.</summary>
        internal static string FindArchive()
        {
            return AssetDatabase.FindAssets(ArchiveName)
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => path.EndsWith("/" + ArchiveName + ".zip"));
        }

        /// <summary>
        /// MyGame, or MyGame2, MyGame3... when that folder, or a scene the game would be named like, exists. Also when
        /// a deleted game of that name left its accounts or its map server, which don't fit a new one.
        /// </summary>
        private static string FreeName()
        {
            var scenes = new HashSet<string>(AssetDatabase.FindAssets("t:Scene").Select(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g))), StringComparer.OrdinalIgnoreCase);
            for (int i = 1; ; ++i)
            {
                string name = i == 1 ? BaseName : BaseName + i;
                string path = "Assets/" + name;
                // Unity loads scenes by name, so two scenes must not share one.
                if (!Directory.Exists(path) && !File.Exists(path) && !File.Exists(path + ".meta") &&
                    !File.Exists(name + ".sqlite3") && !Directory.Exists("builds/" + name + "Server") &&
                    !SceneNames.Any(s => scenes.Contains(name + s)))
                    return name;
            }
        }

        private static void Unpack(string archive, string folder, string name)
        {
            var files = new List<KeyValuePair<string, byte[]>>();
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    using (Stream from = entry.Open())
                    using (var to = new MemoryStream())
                    {
                        from.CopyTo(to);
                        files.Add(new KeyValuePair<string, byte[]>(entry.FullName, to.ToArray()));
                    }
                }
            }

            // Every asset gets a new GUID.
            var guids = new Dictionary<string, string>();
            foreach (KeyValuePair<string, byte[]> file in files.Where(f => f.Key.EndsWith(".meta")))
                guids[GuidPattern.Match(Encoding.UTF8.GetString(file.Value)).Value] = GUID.Generate().ToString();

            string title = ObjectNames.NicifyVariableName(name);
            foreach (KeyValuePair<string, byte[]> file in files)
            {
                string path = folder + "/" + file.Key.Replace(NameToken, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                byte[] content = file.Value;
                if (Array.IndexOf(content, (byte)0) < 0)
                {
                    string text = Encoding.UTF8.GetString(content);
                    text = GuidPattern.Replace(text, m => guids.TryGetValue(m.Value, out string now) ? now : m.Value);
                    text = text.Replace(NameToken, name).Replace(TitleToken, title);
                    content = new UTF8Encoding(false).GetBytes(text);
                }
                File.WriteAllBytes(path, content);
            }
        }

        /// <summary>
        /// Gives the materials the standard shader of the project's render pipeline, and keeps their color and texture.
        /// Materials with a shader of their own are left alone. The archive's are made for URP.
        /// </summary>
        private static void MatchRenderPipeline(string folder)
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            Shader shader = pipeline != null && pipeline.defaultMaterial != null ? pipeline.defaultMaterial.shader : null;
            if (pipeline == null)
                shader = Shader.Find("Standard");
            if (shader == null)
                return;
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { folder }))
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                string now = material.shader == null ? "" : material.shader.name;
                if (material.shader == shader || !StandardShaders.Contains(now))
                    continue;
                bool builtIn = now == "Standard";
                // Read from what is saved, since the URP shader may not be there to answer.
                var saved = new SerializedObject(material);
                Color color = Color.white;
                Texture texture = null;
                Vector2 scale = Vector2.one;
                foreach (SerializedProperty p in Entries(saved, "m_SavedProperties.m_Colors"))
                    if (p.FindPropertyRelative("first").stringValue == (builtIn ? "_Color" : "_BaseColor"))
                        color = p.FindPropertyRelative("second").colorValue;
                foreach (SerializedProperty p in Entries(saved, "m_SavedProperties.m_TexEnvs"))
                {
                    if (p.FindPropertyRelative("first").stringValue != (builtIn ? "_MainTex" : now == "HDRP/Lit" ? "_BaseColorMap" : "_BaseMap"))
                        continue;
                    texture = p.FindPropertyRelative("second.m_Texture").objectReferenceValue as Texture;
                    scale = p.FindPropertyRelative("second.m_Scale").vector2Value;
                }
                material.shader = shader;
                foreach (string property in new[] { "_BaseColor", "_Color" })
                    if (material.HasProperty(property))
                        material.SetColor(property, color);
                foreach (string property in new[] { "_BaseColorMap", "_BaseMap", "_MainTex" })
                {
                    if (!material.HasProperty(property))
                        continue;
                    material.SetTexture(property, texture);
                    material.SetTextureScale(property, scale);
                }
                foreach (string property in new[] { "_Smoothness", "_Glossiness" })
                    if (material.HasProperty(property))
                        material.SetFloat(property, 0.1f);
                EditorUtility.SetDirty(material);
            }
        }

        /// <summary>
        /// HDRP measures light in physical units, so the archive's sun would be far too dim for it, and the picture would
        /// be whatever its automatic exposure makes of that. Gives the scenes with a sun daylight, a sky and an exposure
        /// to match, as the demo's HDRP scenes have. HDRP's types are found by name, because the kit compiles without it.
        /// </summary>
        private static void LightForHdrp(string folder, string[] scenes)
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, folder + "/Art/Lighting.asset");
            AddOverride(profile, "Exposure", "mode", 0, "fixedExposure", 13f); // Fixed, for daylight
            AddOverride(profile, "VisualEnvironment", "skyType", 4); // Physically based
            AddOverride(profile, "PhysicallyBasedSky");
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();

            foreach (string path in scenes)
            {
                Scene scene = EditorSceneManager.OpenScene(path);
                Light sun = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Light>(true)).FirstOrDefault(l => l.type == LightType.Directional);
                if (sun == null)
                    continue;
                Type data = HdrpType("HDAdditionalLightData");
                if (!sun.TryGetComponent(data, out _))
                    sun.gameObject.AddComponent(data);
                sun.lightUnit = LightUnit.Lux;
                sun.intensity = 67500f;
                var volume = new GameObject("Lighting").AddComponent<Volume>();
                volume.sharedProfile = profile;
                EditorSceneManager.SaveScene(scene);
            }
        }

        private static void AddOverride(VolumeProfile profile, string type, params object[] values)
        {
            VolumeComponent component = profile.Add(HdrpType(type));
            component.name = type;
            component.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(component, profile);
            var saved = new SerializedObject(component);
            for (int i = 0; i < values.Length; i += 2)
            {
                SerializedProperty parameter = saved.FindProperty((string)values[i]);
                parameter.FindPropertyRelative("m_OverrideState").boolValue = true;
                SerializedProperty value = parameter.FindPropertyRelative("m_Value");
                if (values[i + 1] is float number)
                    value.floatValue = number;
                else
                    value.intValue = (int)values[i + 1];
            }
            saved.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Type HdrpType(string name)
        {
            return Type.GetType("UnityEngine.Rendering.HighDefinition." + name + ", Unity.RenderPipelines.HighDefinition.Runtime", true);
        }

        private static IEnumerable<SerializedProperty> Entries(SerializedObject from, string path)
        {
            SerializedProperty list = from.FindProperty(path);
            for (int i = 0; list != null && i < list.arraySize; ++i)
                yield return list.GetArrayElementAtIndex(i);
        }

        /// <summary>
        /// Adds the scenes to the end of the shared scene list and, when the active build profile has a list of its own,
        /// to that one too, because Play uses it. The demo comes with such a profile, and it goes when Demo is deleted.
        /// </summary>
        private static void AddToSceneLists(string[] paths)
        {
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            SerializedProperty own = profile == null ? null : new SerializedObject(profile).FindProperty("m_OverrideGlobalSceneList");
            if (own == null || !own.boolValue)
            {
                EditorBuildSettings.scenes = WithScenes(EditorBuildSettings.scenes, paths);
                return;
            }
            profile.scenes = WithScenes(profile.scenes, paths);
            EditorUtility.SetDirty(profile);
            SharedScenes = WithScenes(SharedScenes, paths);
        }

        /// <summary>
        /// The shared scene list. `EditorBuildSettings.scenes` is that too, unless the active build profile has a list of
        /// its own. The property for that case isn't public in the first Unity 6.0 releases, so it is looked up by name.
        /// Where it is missing, the shared list stays as it was: Play uses the profile's.
        /// </summary>
        internal static EditorBuildSettingsScene[] SharedScenes
        {
            get { return GlobalScenes == null ? EditorBuildSettings.scenes : (EditorBuildSettingsScene[])GlobalScenes.GetValue(null); }
            set { GlobalScenes?.SetValue(null, value); }
        }

        private static PropertyInfo GlobalScenes
        {
            get { return typeof(EditorBuildSettings).GetProperty("globalScenes", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic); }
        }

        private static EditorBuildSettingsScene[] WithScenes(EditorBuildSettingsScene[] list, string[] paths)
        {
            // An entry with the same path is left from a game that was deleted.
            return list.Where(s => !paths.Contains(s.path)).Concat(paths.Select(p => new EditorBuildSettingsScene(p, true))).ToArray();
        }
    }
}
