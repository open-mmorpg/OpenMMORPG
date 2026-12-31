using System.IO;
using System.Linq;
using MultiplayerARPG;
using NUnit.Framework;
using OpenMMORPG.Setup;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// `Tools > Open MMORPG > Create Blank Project` still makes a whole game from its archive
    /// (Tools/Install/OpenMMORPG_BlankProject.zip). A kit script or asset the game uses that is renamed or removed
    /// shows up here. The game each test makes is deleted again, and the scene list put back.
    /// </summary>
    [Category(TestCategories.Content)]
    public class BlankProjectTests
    {
        private string _folder;
        private SceneSetup[] _openScenes;
        private EditorBuildSettingsScene[] _scenes;
        private EditorBuildSettingsScene[] _sharedScenes;

        [OneTimeSetUp]
        public void MakeOne()
        {
            _openScenes = EditorSceneManager.GetSceneManagerSetup();
            _scenes = EditorBuildSettings.scenes;
            _sharedScenes = BlankProjectCreator.SharedScenes;
            _folder = BlankProjectCreator.Create();
        }

        [OneTimeTearDown]
        public void DeleteIt()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (_folder != null)
                AssetDatabase.DeleteAsset(_folder);
            BlankProjectCreator.SharedScenes = _sharedScenes;
            EditorBuildSettings.scenes = _scenes;
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null)
                EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            if (_openScenes.Length > 0 && _openScenes.All(s => !string.IsNullOrEmpty(s.path)))
                EditorSceneManager.RestoreSceneManagerSetup(_openScenes);
        }

        private string Name => Path.GetFileName(_folder);

        private string[] Assets => AssetDatabase.FindAssets("", new[] { _folder }).Distinct()
            .Select(AssetDatabase.GUIDToAssetPath).Where(p => !AssetDatabase.IsValidFolder(p)).ToArray();

        [Test]
        public void ItsScenesAreInTheSceneListAndTheFirstIsOpen()
        {
            string[] scenes = BlankProjectCreator.SceneNames.Select(s => _folder + "/Scenes/" + Name + s + ".unity").ToArray();
            Assert.That(EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path), Is.SupersetOf(scenes));
            Assert.That(BlankProjectCreator.SharedScenes.Where(s => s.enabled).Select(s => s.path), Is.SupersetOf(scenes));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(scenes[0]));
        }

        [Test]
        public void NoNamesAreLeftToFillIn()
        {
            foreach (string path in Assets.Where(p => !p.EndsWith(".png")))
            {
                string text = path + File.ReadAllText(path);
                Assert.That(text, Does.Not.Contain(BlankProjectCreator.NameToken), path);
                Assert.That(text, Does.Not.Contain(BlankProjectCreator.TitleToken), path);
            }
        }

        [Test]
        public void ItUsesNothingFromTheDemo()
        {
            string[] demo = AssetDatabase.GetDependencies(Assets, true).Where(p => p.Contains("/Demo/")).ToArray();
            Assert.That(demo, Is.Empty);
        }

        [Test]
        public void NoScriptIsMissing()
        {
            foreach (string path in Assets.Where(p => p.EndsWith(".prefab")))
                AssertScripts(AssetDatabase.LoadAssetAtPath<GameObject>(path), path);
            foreach (string path in Assets.Where(p => p.EndsWith(".asset")))
                Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Not.Null, path + " does not load.");
            foreach (string path in Assets.Where(p => p.EndsWith(".unity") && p != SceneManager.GetActiveScene().path))
            {
                Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                foreach (GameObject root in scene.GetRootGameObjects())
                    AssertScripts(root, path);
                EditorSceneManager.CloseScene(scene, true);
            }
            foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
                AssertScripts(root, SceneManager.GetActiveScene().path);
        }

        [Test]
        public void TheGameKnowsItsCharacterAndMap()
        {
            var database = AssetDatabase.LoadAssetAtPath<GameDatabase>(_folder + "/Data/GameDatabase.asset");
            Assert.That(database.playerCharacterEntities, Has.Length.EqualTo(1).And.All.Not.Null);
            Assert.That(database.playerCharacters, Has.Length.EqualTo(1).And.All.Not.Null);
            Assert.That(database.mapInfos, Has.Length.EqualTo(1).And.All.Not.Null);
            Assert.That(database.mapInfos[0].Id, Is.EqualTo(Name + "Map"));
        }

        [Test]
        public void ItsMapServerIsItsOwn()
        {
            string init = _folder + "/Scenes/" + Name + BlankProjectCreator.MmoInitScene + ".unity";
            Assert.That(MapServerBuilder.FindInitScenes(), Does.Contain(init));
            Assert.That(MapServerBuilder.ExePath(init), Is.EqualTo("./builds/" + Name + "Server/" + Name + "Server.exe"));
            string[] scenes = MapServerBuilder.ScenesFor(init);
            Assert.That(scenes[0], Is.EqualTo(init));
            Assert.That(scenes, Does.Contain(_folder + "/Scenes/" + Name + "Map.unity"));
            Assert.That(scenes, Has.None.Contains("/Demo/"));
        }

        private static void AssertScripts(GameObject root, string path)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                Assert.That(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject), Is.Zero, path + ": " + t.name + " has a missing script.");
        }
    }
}
