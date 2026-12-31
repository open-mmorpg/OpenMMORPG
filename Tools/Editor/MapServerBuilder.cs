using System.IO;
using System.Linq;
using MultiplayerARPG.MMO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace OpenMMORPG.Setup
{
    /// <summary>
    /// `Tools > Open MMORPG > Build > Build Map Server` builds the program that hosts a map in the MMO version of a
    /// game: a Dedicated Server build of this project, put where the game's MapSpawnNetworkManager starts it from.
    /// It is for the game whose MMO init scene is open, or for the only one in the scene list. The demo has a command
    /// of its own, with its own build profile.
    ///
    /// Pressing Play in the MMO init scene of a blank project before there is a build offers to make it, since the
    /// game would otherwise stop at the character list without a word.
    /// </summary>
    [InitializeOnLoad]
    public static class MapServerBuilder
    {
        private const string MenuPath = "Tools/Open MMORPG/Build/Build Map Server";
        private const string WindowTitle = "Build Map Server";
        private const string DemoFolder = "/OpenMMORPG/Demo/";

        static MapServerBuilder()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        [MenuItem(MenuPath, false, -1002)]
        private static void BuildFromMenu()
        {
            string[] games = FindInitScenes();
            if (games.Length != 1)
            {
                EditorUtility.DisplayDialog(WindowTitle, games.Length == 0
                    ? "There is no MMO init scene in the scene list. Open the one of your game, such as MyGameInitMMO, and try again."
                    : "Several games in this project have an MMO init scene:\n\n" + string.Join("\n", games) + "\n\nOpen the one to build, and try again.", "OK");
                return;
            }
            BuildWithDialogs(games[0]);
        }

        [MenuItem(MenuPath, true)]
        private static bool CanBuild()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling;
        }

        private static bool BuildWithDialogs(string initScene)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                EditorUtility.DisplayDialog(WindowTitle, "This command makes a Windows server, so it only works in the Windows editor. On other platforms, make a Dedicated Server build yourself, and set its path on the MapSpawnNetworkManager of your game.", "OK");
                return false;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return false;
            if (!EveryQualityLevelHasAPipeline() && !EditorUtility.DisplayDialog(WindowTitle,
                    "This project has no default render pipeline asset (Project Settings > Graphics), and not every Quality level has one. " +
                    "On Unity 7, a server build can then take hours and tens of gigabytes of memory on URP's shaders.",
                    "Build Anyway", "Cancel"))
                return false;
            BuildReport report = Build(initScene);
            if (report.summary.result == BuildResult.Cancelled)
                return false;
            bool ok = report.summary.result == BuildResult.Succeeded;
            EditorUtility.DisplayDialog(WindowTitle, ok
                ? "The map server is in " + ExePath(initScene) + ". Press Play in " + Path.GetFileNameWithoutExtension(initScene) + " to use it.\n\nBuild it again whenever you change a map, a character or other game data."
                : "The map server could not be built. The console has the errors.\n\nIt needs Windows Dedicated Server Build Support: in the Unity Hub, open Installs, then Add modules for this editor.", "OK");
            return ok;
        }

        /// <summary>Builds the map server of the game with this MMO init scene, without asking anything.</summary>
        public static BuildReport Build(string initScene)
        {
            string exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), ExePath(initScene)));
            Directory.CreateDirectory(Path.GetDirectoryName(exe));
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            StandaloneBuildSubtarget subtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
            BuildReport report;
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = ScenesFor(initScene),
                    locationPathName = exe,
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    subtarget = (int)StandaloneBuildSubtarget.Server,
                    // As in the demo's server: the game refers to its scenes and prefabs directly.
                    extraScriptingDefines = new[] { "DISABLE_ADDRESSABLES" },
                });
            }
            finally
            {
                // The build leaves the editor on the Dedicated Server target, where it compiles as a server and Play doesn't work.
                if (EditorUserBuildSettings.activeBuildTarget != target)
                    EditorUserBuildSettings.SwitchActiveBuildTarget(BuildPipeline.GetBuildTargetGroup(target), target);
                EditorUserBuildSettings.standaloneBuildSubtarget = subtarget;
            }
            if (report.summary.result == BuildResult.Succeeded)
                Debug.Log("[Open MMORPG] Built the map server of " + initScene + " to " + exe + " in " + report.summary.totalTime.TotalSeconds.ToString("F0") + " s.");
            else
                Debug.LogError("[Open MMORPG] The map server of " + initScene + " was not built: " + report.summary.result + ", " + report.summary.totalErrors + " error(s).");
            return report;
        }

        /// <summary>The init scene first, because a build starts with the first, then all others in the scene list. Not the demo's.</summary>
        internal static string[] ScenesFor(string initScene)
        {
            return new[] { initScene }.Concat(EditorBuildSettings.scenes
                .Where(s => s.enabled && File.Exists(s.path) && !s.path.Contains(DemoFolder)).Select(s => s.path)).Distinct().ToArray();
        }

        /// <summary>The open scene when it is an MMO init scene, else every one in the scene list. Not the demo's.</summary>
        internal static string[] FindInitScenes()
        {
            string open = SceneManager.GetActiveScene().path;
            if (IsInitScene(open))
                return new[] { open };
            return EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).Distinct().Where(IsInitScene).ToArray();
        }

        private static bool IsInitScene(string path)
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path) && !path.Contains(DemoFolder) &&
                AssetDatabase.GetDependencies(path, true).Any(d => d.EndsWith("/MapSpawnNetworkManager.cs")) && ExePath(path) != null;
        }

        /// <summary>Where Play starts the game's map servers from, relative to the project folder. Null if the scene starts none.</summary>
        internal static string ExePath(string initScene)
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(initScene);
            try
            {
                MapSpawnNetworkManager spawner = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MapSpawnNetworkManager>(true)).FirstOrDefault();
                return spawner == null ? null : spawner.isOverrideExePath ? spawner.overrideExePath : spawner.spawnExePath;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // As in the demo's build tools, which are gone when Demo is deleted.
        private static bool EveryQualityLevelHasAPipeline()
        {
            return GraphicsSettings.defaultRenderPipeline != null ||
                Enumerable.Range(0, QualitySettings.names.Length).All(i => QualitySettings.GetRenderPipelineAssetAt(i) != null);
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode || Application.isBatchMode)
                return;
            Scene scene = SceneManager.GetActiveScene();
            // Only a game of Create Blank Project: another one may well start its map servers in its own way.
            if (!scene.name.EndsWith(BlankProjectCreator.MmoInitScene) || !IsInitScene(scene.path))
                return;
            string game = scene.name.Substring(0, scene.name.Length - BlankProjectCreator.MmoInitScene.Length), exe = ExePath(scene.path);
            if (Path.GetFileName(exe) != game + "Server.exe" || File.Exists(Path.Combine(Path.GetDirectoryName(Application.dataPath), exe)))
                return;
            int answer = EditorUtility.DisplayDialogComplex(WindowTitle,
                "In the MMO version each map runs in a program of its own, a build of this project. There is none yet, so you could log in and make a character, but not enter the map.\n\nBuild it now? It takes a few minutes the first time.",
                "Build", "Cancel", "Play Anyway");
            if (answer == 2)
                return;
            EditorApplication.isPlaying = false;
            if (answer == 0)
                EditorApplication.delayCall += () => BuildWithDialogs(scene.path);
        }
    }
}
