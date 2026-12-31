using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace OpenMMORPG.KitUpdater.Tests
{
    public class KitMergingTests
    {
        private const string Original = "one\ntwo\nthree\nfour\nfive\n";
        private const string Mine = "one\nMINE\nthree\nfour\nfive\n";
        private const string Theirs = "one\ntwo\nthree\nfour\nTHEIRS\n";

        private class FakeFiles : IKitFiles
        {
            public readonly Dictionary<string, string> files = new Dictionary<string, string>();

            public Task<byte[]> FetchAsync(string kitRelativePath, CancellationToken cancel)
            {
                if (!files.TryGetValue(kitRelativePath, out string text))
                    throw new IOException(kitRelativePath + ": HTTP 404");
                return Task.FromResult(B(text));
            }
        }

        private FakeFiles _old;
        private FakeFiles _new;
        private KitUpdatePlan _plan;
        private Dictionary<string, string> _mine;

        [SetUp]
        public void SetUp()
        {
            _old = new FakeFiles();
            _new = new FakeFiles();
            _mine = new Dictionary<string, string>();
            _plan = new KitUpdatePlan
            {
                installed = new KitManifest { version = "1.0.0", tag = "v1.0.0", files = new Dictionary<string, KitManifestEntry>() },
                target = new KitManifest { version = "1.1.0", tag = "v1.1.0", files = new Dictionary<string, KitManifestEntry>() },
            };
        }

        private static byte[] B(string text) { return Encoding.UTF8.GetBytes(text); }

        private KitAction Edited(string path, string original, string mine, string theirs)
        {
            _old.files[path] = original;
            _new.files[path] = theirs;
            _mine["Assets/Kit/" + path] = mine;
            _plan.target.files[path] = new KitManifestEntry { path = path, hash = KitHash.Of(B(theirs)) };
            var action = new KitAction
            {
                kind = KitActionKind.EditedByYou, guid = path, path = path, content = true,
                currentPath = "Assets/Kit/" + path, targetPath = "Assets/Kit/" + path,
                origin = new KitOrigin { tag = "v1.0.0", path = path, hash = KitHash.Of(B(original)) },
            };
            _plan.actions.Add(action);
            return action;
        }

        private bool Prepare(Func<int, int, bool> progress = null)
        {
            return KitMerging.Prepare(_plan, tag => tag == "v1.0.0" ? _old : new FakeFiles(), _new, p => B(_mine[p]), null, progress);
        }

        [Test]
        public void ACleanMerge_IsChosen()
        {
            KitAction action = Edited("A.cs", Original, Mine, Theirs);
            Assert.That(Prepare(), Is.True);
            Assert.That(action.choice, Is.EqualTo(KitEditChoice.Merge));
            Assert.That(Encoding.UTF8.GetString(action.merge.merged), Is.EqualTo("one\nMINE\nthree\nfour\nTHEIRS\n"));
            Assert.That(action.mergedFrom, Is.EqualTo(KitHash.Of(B(Mine))));
        }

        [Test]
        public void AConflict_KeepsTheUsersFile()
        {
            KitAction action = Edited("A.cs", Original, Mine, "one\nTHEIRS\nthree\nfour\nfive\n");
            Prepare();
            Assert.That(action.choice, Is.EqualTo(KitEditChoice.Keep));
            Assert.That(action.merge.conflicts, Is.EqualTo(1));
        }

        [Test]
        public void AVersionThatIsNotTheOneInTheManifest_IsNotMerged()
        {
            KitAction action = Edited("A.cs", Original, Mine, Theirs);
            _old.files["A.cs"] = "something else\n";
            Prepare();
            Assert.That(action.choice, Is.EqualTo(KitEditChoice.Keep));
            Assert.That(action.merge.problem, Does.Contain("does not match"));
        }

        [Test]
        public void AFileThatCannotBeFetched_DoesNotStopTheOthers()
        {
            KitAction gone = Edited("A.cs", Original, Mine, Theirs);
            KitAction fine = Edited("B.cs", Original, Mine, Theirs);
            _old.files.Remove("A.cs");
            Assert.That(Prepare(), Is.True);
            Assert.That(gone.choice, Is.EqualTo(KitEditChoice.Keep));
            Assert.That(gone.merge.problem, Does.Contain("404"));
            Assert.That(fine.choice, Is.EqualTo(KitEditChoice.Merge));
        }

        [Test]
        public void WithoutAReleaseToMergeFrom_TheFileIsKept()
        {
            KitAction testBuild = Edited("A.cs", Original, Mine, Theirs);
            testBuild.origin.tag = null;
            KitAction added = Edited("B.cs", Original, Mine, Theirs);
            added.origin = null;
            KitAction prefab = Edited("C.prefab", Original, Mine, Theirs);
            Prepare();
            foreach (KitAction action in new[] { testBuild, added, prefab })
            {
                Assert.That(action.choice, Is.EqualTo(KitEditChoice.Keep), action.path);
                Assert.That(action.merge.problem, Is.Not.Null, action.path);
            }
        }
    }

    public class KitOriginsTests
    {
        private const string Path = "Assets/OpenMMORPG/A.cs";

        private static KitManifest Release(string version, string hash)
        {
            return new KitManifest
            {
                version = version, tag = "v" + version,
                files = new Dictionary<string, KitManifestEntry> { { "a", new KitManifestEntry { path = "A.cs", hash = hash } } },
            };
        }

        private static KitPastUpdate Past(KitManifest from, string to, params string[] changed)
        {
            return new KitPastUpdate { from = from, to = to, changed = new HashSet<string>(changed) };
        }

        private static KitOrigins Origins(KitManifest installed, params KitPastUpdate[] past)
        {
            return new KitOrigins(installed, new Dictionary<string, KitOrigin>(), past);
        }

        [Test]
        public void WithoutEarlierUpdates_ItIsTheInstalledRelease()
        {
            Assert.That(Origins(Release("1.2", "h2")).Of("a", Path).tag, Is.EqualTo("v1.2"));
        }

        [Test]
        public void AFileEarlierUpdatesLeftAlone_IsBasedOnTheReleaseBeforeThem()
        {
            KitOrigins origins = Origins(Release("1.2", "h2"), Past(Release("1.1", "h1"), "1.2"), Past(Release("1.0", "h0"), "1.1"));
            Assert.That(origins.Of("a", Path).tag, Is.EqualTo("v1.0"));
        }

        [Test]
        public void AnUpdateThatWroteTheFile_EndsTheSearch()
        {
            KitOrigins origins = Origins(Release("1.2", "h2"), Past(Release("1.1", "h1"), "1.2"), Past(Release("1.0", "h0"), "1.1", Path));
            Assert.That(origins.Of("a", Path).tag, Is.EqualTo("v1.1"));
        }

        [Test]
        public void AnUpdateThatWasRestored_IsPassedOver()
        {
            // 1.0 to 1.1, then 1.1 to 1.2, restored.
            KitOrigins origins = Origins(Release("1.1", "h1"), Past(Release("1.1", "h1"), "1.2"), Past(Release("1.0", "h0"), "1.1"));
            Assert.That(origins.Of("a", Path).tag, Is.EqualTo("v1.0"));
        }

        [Test]
        public void ARelease_ThatDidNotChangeTheFile_IsAsGoodAsTheOneBefore()
        {
            Assert.That(Origins(Release("1.2", "h1"), Past(Release("1.1", "h1"), "1.2")).Of("a", Path).hash, Is.EqualTo("h1"));
        }

        [Test]
        public void AfterAnUpdate_OnlyKeptFilesAreRecorded()
        {
            KitManifest target = Release("1.3", "h3");
            foreach (string guid in new[] { "kept", "merged", "earlier" })
                target.files[guid] = new KitManifestEntry { path = guid, hash = "h3" };
            var plan = new KitUpdatePlan { target = target };
            var origin = new KitOrigin { tag = "v1.0", path = "x", hash = "h" };
            foreach (KitEditChoice choice in new[] { KitEditChoice.Keep, KitEditChoice.Merge })
            {
                plan.actions.Add(new KitAction
                {
                    kind = KitActionKind.EditedByYou, guid = choice == KitEditChoice.Keep ? "kept" : "merged", content = true, choice = choice, origin = origin,
                });
            }
            var before = new Dictionary<string, KitOrigin> { { "merged", origin }, { "earlier", origin }, { "gone", origin } };
            Assert.That(KitOrigins.After(plan, before).Keys, Is.EquivalentTo(new[] { "kept", "earlier" }));
        }
    }
}
