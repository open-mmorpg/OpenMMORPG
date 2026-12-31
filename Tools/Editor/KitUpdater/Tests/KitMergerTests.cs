using System.Text;
using NUnit.Framework;

namespace OpenMMORPG.KitUpdater.Tests
{
    public class KitMergerTests
    {
        private const string Original = "one\ntwo\nthree\nfour\nfive\nsix\nseven\n";

        private static byte[] B(string text) { return Encoding.UTF8.GetBytes(text); }
        private static string S(byte[] data) { return Encoding.UTF8.GetString(data); }

        private static KitMergeResult Merge(string mine, string theirs, string original = Original, string path = "A.cs")
        {
            return KitMerger.Merge(path, B(original), B(mine), B(theirs), "yours", "1.9.0");
        }

        [Test]
        public void ChangesInDifferentPlaces_AreBothKept()
        {
            KitMergeResult result = Merge("one\nTWO\nthree\nfour\nfive\nsix\nseven\n", "zero\none\ntwo\nthree\nfour\nsix\nSEVEN\n");
            Assert.That(result.Clean, Is.True);
            Assert.That(S(result.merged), Is.EqualTo("zero\none\nTWO\nthree\nfour\nsix\nSEVEN\n"));
        }

        [Test]
        public void ChangesToTheSameLine_Conflict_AndAreMarked()
        {
            KitMergeResult result = Merge("one\nmine\nthree\nfour\nfive\nsix\nseven\n", "one\ntheirs\nthree\nfour\nfive\nsix\nSEVEN\n");
            Assert.That(result.conflicts, Is.EqualTo(1));
            Assert.That(result.Clean, Is.False);
            Assert.That(S(result.merged), Is.EqualTo(
                "one\n<<<<<<< yours\nmine\n=======\ntheirs\n>>>>>>> 1.9.0\nthree\nfour\nfive\nsix\nSEVEN\n"));
        }

        [Test]
        public void TheSameChangeOnBothSides_IsNotAConflict()
        {
            KitMergeResult result = Merge("one\nTWO\nthree\nfour\nfive\nsix\nseven\n", "one\nTWO\nthree\nfour\nfive\nsix\nSEVEN\n");
            Assert.That(result.Clean, Is.True);
            Assert.That(S(result.merged), Is.EqualTo("one\nTWO\nthree\nfour\nfive\nsix\nSEVEN\n"));
        }

        [Test]
        public void ALineTheUserRemoved_AndTheReleaseChanged_Conflicts()
        {
            Assert.That(Merge("one\nthree\nfour\nfive\nsix\nseven\n", "one\nTWO\nthree\nfour\nfive\nsix\nseven\n").conflicts, Is.EqualTo(1));
        }

        [Test]
        public void OnlyOneSideChanged_GivesThatSide()
        {
            const string changed = "one\nTWO\nthree\n";
            Assert.That(S(Merge(Original, changed).merged), Is.EqualTo(changed));
            Assert.That(S(Merge(changed, Original).merged), Is.EqualTo(changed));
        }

        [Test]
        public void TheUsersLineEndingsAndByteOrderMark_AreKept()
        {
            string mine = "\uFEFF" + "one\nTWO\nthree\nfour\nfive\nsix\nseven\n".Replace("\n", "\r\n");
            KitMergeResult result = Merge(mine, "one\ntwo\nthree\nfour\nfive\nsix\nSEVEN\n");
            Assert.That(result.Clean, Is.True);
            Assert.That(S(result.merged), Is.EqualTo("\uFEFF" + "one\r\nTWO\r\nthree\r\nfour\r\nfive\r\nsix\r\nSEVEN\r\n"));
        }

        [Test]
        public void BytesThatAreNotUtf8_ComeThroughUnchanged()
        {
            byte[] mine = Encoding.GetEncoding("ISO-8859-1").GetBytes("caf\u00e9\ntwo\nthree\nfour\nfive\nsix\nseven\n");
            KitMergeResult result = KitMerger.Merge("A.cs", B(Original), mine, B("one\ntwo\nthree\nfour\nfive\nsix\nSEVEN\n"));
            Assert.That(result.Clean, Is.True);
            Assert.That(result.merged[3], Is.EqualTo(0xE9));
        }

        [Test]
        public void AMissingFinalNewline_StaysAsTheChangingSideHasIt()
        {
            Assert.That(S(Merge("a\nb", "A\nb\n", "a\nb\n").merged), Does.Contain("A").Or.Contain("<<<"));
            Assert.That(S(Merge("a\nb\nc\nd", "A\nb\nc\nd\n", "a\nb\nc\nd\n").merged), Is.EqualTo("A\nb\nc\nd"));
        }

        [TestCase("Scene.unity")]
        [TestCase("Thing.prefab")]
        [TestCase("Icon.png")]
        [TestCase("Data.asset")]
        public void AssetsAreNotMerged(string path)
        {
            KitMergeResult result = Merge("one\n", "two\n", Original, path);
            Assert.That(result.merged, Is.Null);
            Assert.That(result.problem, Is.Not.Null);
        }

        [Test]
        public void BinaryDataInATextFile_IsNotMerged()
        {
            Assert.That(KitMerger.Merge("A.txt", B(Original), new byte[] { 65, 0, 66 }, B("two\n")).merged, Is.Null);
        }

        [Test]
        public void Json_ThatDoesNotSurviveTheMerge_IsNotMerged()
        {
            // Each side adds a last entry; by lines that merges, but the comma between them is missing.
            const string original = "{\n  \"a\": 1,\n\n  \"b\": 2\n}\n";
            KitMergeResult result = Merge("{\n  \"a\": 1\n\n  \"b\": 2\n}\n", "{\n  \"a\": 1,\n\n  \"b\": 3\n}\n", original, "x.asmdef");
            Assert.That(result.merged, Is.Null);
            Assert.That(result.problem, Does.Contain("JSON"));
        }
    }
}
