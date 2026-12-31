using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace OpenMMORPG.KitUpdater.Tests
{
    public class KitAddonsTests
    {
        private static List<KitAddonProblem> Unmet(string requires, KitAddonEnvironment project)
        {
            return KitAddonRequirements.Of(JObject.Parse("{\"requires\": " + requires + "}")).Unmet(project);
        }

        private static KitAddonEnvironment Project(string kit = "1.8.3", string unity = "6000.3.29f1")
        {
            return new KitAddonEnvironment { kitVersion = kit, unityVersion = unity, defines = new[] { "HAS_THIS" }, assemblies = new[] { "Some.Product" } };
        }

        [Test]
        public void EverythingMet()
        {
            Assert.That(Unmet("{\"kit\": \"1.6.9\", \"unity\": \"6000.3\", \"defines\": [\"HAS_THIS\"], \"products\": [{\"name\": \"P\", \"assembly\": \"Some.Product\"}]}", Project()), Is.Empty);
        }

        [Test]
        public void AnOlderKit_IsSaidToNeedUpdating()
        {
            KitAddonProblem problem = Unmet("{\"kit\": \"1.6.9\"}", Project("1.6.0")).Single();
            Assert.That(problem.kit, Is.True);
            Assert.That(problem.message, Does.Contain("1.6.9").And.Contain("1.6.0"));
        }

        [TestCase(null)]
        [TestCase("dev")]
        public void AnUnknownKitVersion_IsNotHeldAgainstTheAddon(string version)
        {
            Assert.That(Unmet("{\"kit\": \"1.6.9\"}", Project(version)), Is.Empty);
        }

        [Test]
        public void OlderUnity_MissingProduct_AndMissingDefine_AreEachListed()
        {
            List<KitAddonProblem> unmet = Unmet("{\"unity\": \"6000.4\", \"defines\": [\"NOT_THIS\"], " +
                "\"products\": [{\"name\": \"UMA 3\", \"assembly\": \"UMA_Core\", \"url\": \"https://example.com\"}]}", Project());
            Assert.That(unmet.Count, Is.EqualTo(3));
            Assert.That(unmet.Any(p => p.message.Contains("UMA 3") && p.url == "https://example.com"), Is.True);
            Assert.That(unmet.Any(p => p.message.Contains("NOT_THIS")), Is.True);
            Assert.That(unmet.Any(p => p.kit), Is.False);
        }

        [TestCase("null")]
        [TestCase("\"1.6.9\"")]
        [TestCase("{\"kit\": 1.6, \"defines\": \"X\", \"products\": [\"UMA\", {\"name\": \"no assembly\"}]}")]
        public void AMistakeInThePackageJson_IsIgnored(string requires)
        {
            Assert.That(Unmet(requires, Project("1.0.0")), Is.Empty);
        }

        [Test]
        public void ALinkThatIsNotAWebPage_IsDropped()
        {
            Assert.That(Unmet("{\"products\": [{\"assembly\": \"X\", \"url\": \"file:///c:/x.exe\"}]}", Project()).Single().url, Is.Null);
        }

        [Test]
        public void AFileBelongsToTheAddonWhoseFolderItIsIn()
        {
            var folders = new Dictionary<string, string> { { "Assets/OpenMMORPG_addons/UI/HueUI", "Hue UI" }, { "Assets/Vendor/Mesh", "Server Meshing" } };
            Assert.That(KitAddonCatalog.OwnerOf("Assets\\Vendor\\Mesh\\Scripts\\A.cs", folders), Is.EqualTo("Server Meshing"));
            Assert.That(KitAddonCatalog.OwnerOf("Assets/OpenMMORPG_addons/UI/HueUI/A.cs", folders), Is.EqualTo("Hue UI"));
            Assert.That(KitAddonCatalog.OwnerOf("Assets/OpenMMORPG_addons/Tools/Mine/A.cs", folders), Is.EqualTo("Mine"));
            Assert.That(KitAddonCatalog.OwnerOf("Assets/OpenMMORPG/Core/A.cs", folders), Is.Null);
            Assert.That(KitAddonCatalog.OwnerOf("", folders), Is.Null);
        }

        [Test]
        public void TheFailureMessage_DoesNotBlameTheUpdateForWhatWasThereBefore()
        {
            var state = new KitUpdater.State { from = "1.6.0", to = "1.8.3" };
            Assert.That(KitUpdater.FailureMessage(state, false), Does.Contain("but the project does not compile"));
            state.hadErrors = true;
            Assert.That(KitUpdater.FailureMessage(state, false), Does.Contain("before the update"));
            state.outdatedAddons.Add("Tutorial");
            state.unmerged.Add(new KitUpdater.Unmerged { path = "Assets/OpenMMORPG/A.cs" });
            Assert.That(KitUpdater.FailureMessage(state, false), Does.Contain("Tutorial").And.Contain("1 file(s) you edited were left"));
            state.brokenAddons.Add("Hue UI");
            Assert.That(KitUpdater.FailureMessage(state, true), Does.Contain("Hue UI").And.Contain("Addon Manager"));
        }
    }
}
