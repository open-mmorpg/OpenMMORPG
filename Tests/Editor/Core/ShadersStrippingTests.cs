using MultiplayerARPG;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.Build.Profile;
#endif

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// <see cref="ShadersStripping"/> leaves a server build without shader variants. It has to tell a server
    /// from the build it is given, not from how the editor's own scripts were compiled: a client built from
    /// an editor that was last on the Server subtarget once lost every variant and drew solid magenta. These
    /// hold whichever subtarget the editor running them is on.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class ShadersStrippingTests
    {
        [Test]
        public void TheDedicatedServerSubtargetIsAServer()
        {
            Assert.That(ShadersStripping.IsServer(BuildTargetGroup.Standalone, StandaloneBuildSubtarget.Server), Is.True);
        }

        [Test]
        public void APlayerBuildIsNotAServer()
        {
            // Unless the project names the symbol itself, the way a server was built before the subtarget existed
            string[] symbols = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Standalone).Split(';');
            Assume.That(ShadersStripping.HasServerSymbol(symbols), Is.False);
#if UNITY_6000_0_OR_NEWER
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            Assume.That(profile != null && ShadersStripping.HasServerSymbol(profile.scriptingDefines), Is.False);
#endif
            Assert.That(ShadersStripping.IsServer(BuildTargetGroup.Standalone, StandaloneBuildSubtarget.Player), Is.False);
        }

        [Test]
        public void TheServerSymbolIsFoundAmongOthers()
        {
            Assert.That(ShadersStripping.HasServerSymbol(new[] { "STEAMWORKS_NET", " UNITY_SERVER" }), Is.True);
            Assert.That(ShadersStripping.HasServerSymbol(new[] { "STEAMWORKS_NET", "NOT_UNITY_SERVER", "" }), Is.False);
            Assert.That(ShadersStripping.HasServerSymbol(null), Is.False);
        }
    }
}
