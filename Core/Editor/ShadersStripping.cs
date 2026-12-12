using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.Build.Profile;
#endif
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;

namespace MultiplayerARPG
{
    /// <summary>
    /// Leaves every shader variant out of a server build. A server draws nothing, and without this a
    /// dedicated-server build compiles and ships the same variants as a client.
    ///
    /// Whether a build is a server is read from the build, not from <c>#if UNITY_SERVER</c>. In editor code that
    /// symbol says how the editor's scripts were last compiled: which subtarget the editor was on at its last
    /// script reload. A build started from a script (<c>BuildPipeline.BuildPlayer</c> with a build profile or a
    /// subtarget, as Build Demo Map Server and <see cref="Builder"/> do) can be for the other subtarget, and the
    /// editor's scripts are not reloaded before it runs. Going by the symbol, a client built from an editor left
    /// on the Server subtarget lost every variant and drew solid magenta, and a server built from an editor on
    /// the Player subtarget kept them all.
    /// </summary>
    [NoAutoStaticsCleanup]
    class ShadersStripping : IPreprocessShaders
    {
        private const string ServerSymbol = "UNITY_SERVER";

        // What PlayerBuildStart found for the player build in progress. Read only while BuildPipeline.isBuildingPlayer,
        // and every player build sets it first, so a value left by an earlier build is never used.
        private static bool s_playerBuildSeen;
        private static bool s_playerBuildIsServer;

        public int callbackOrder => 0;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (IsServerBuild())
                data.Clear();
        }

        /// <summary>
        /// Whether the shaders now being processed are for a server. In a player build, what that build is.
        /// Asset bundles and Addressables content built on their own have no build report, and are built for the
        /// editor's active target.
        /// </summary>
        internal static bool IsServerBuild()
        {
            if (BuildPipeline.isBuildingPlayer && s_playerBuildSeen)
                return s_playerBuildIsServer;
            return IsServer(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget),
                EditorUserBuildSettings.standaloneBuildSubtarget);
        }

        /// <summary>
        /// A server is the Dedicated Server subtarget, for which Unity defines <c>UNITY_SERVER</c> itself, or
        /// any target whose scripting define symbols name it (how a server was built before Unity had the subtarget).
        /// </summary>
        internal static bool IsServer(BuildTargetGroup group, StandaloneBuildSubtarget subtarget)
        {
            if (group == BuildTargetGroup.Standalone && subtarget == StandaloneBuildSubtarget.Server)
                return true;
            if (group == BuildTargetGroup.Unknown)
                return false;
            if (HasServerSymbol(PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(group)).Split(';')))
                return true;
#if UNITY_6000_0_OR_NEWER
            // A build profile's symbols are added to the target's, and the profile being built is the active one
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null && HasServerSymbol(profile.scriptingDefines))
                return true;
#endif
            return false;
        }

        internal static bool HasServerSymbol(string[] symbols)
        {
            if (symbols == null)
                return false;
            foreach (string symbol in symbols)
            {
                if (symbol != null && symbol.Trim() == ServerSymbol)
                    return true;
            }
            return false;
        }

        /// <summary>Notes what each player build is, before anything in it compiles a shader.</summary>
        class PlayerBuildStart : IPreprocessBuildWithReport
        {
            public int callbackOrder => int.MinValue;

            public void OnPreprocessBuild(BuildReport report)
            {
                BuildSummary summary = report.summary;
                // The subtarget is only there to ask for on a standalone build
                StandaloneBuildSubtarget subtarget = summary.platformGroup == BuildTargetGroup.Standalone
                    ? summary.GetSubtarget<StandaloneBuildSubtarget>()
                    : StandaloneBuildSubtarget.Player;
                s_playerBuildIsServer = IsServer(summary.platformGroup, subtarget);
                s_playerBuildSeen = true;
                if (s_playerBuildIsServer)
                    Debug.Log("[Open MMORPG] This is a server build: its shaders are built without variants.");
            }
        }
    }
}
