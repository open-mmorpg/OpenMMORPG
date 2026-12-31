using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace OpenMMORPG.KitUpdater
{
    /// <summary>The project as an addon's requirements see it.</summary>
    public class KitAddonEnvironment
    {
        /// <summary>The kit's version, or null when it is not known (a git checkout).</summary>
        public string kitVersion;
        public string unityVersion;
        public ICollection<string> defines = new string[0];
        /// <summary>Names of the assemblies in the project, without ".dll".</summary>
        public ICollection<string> assemblies = new string[0];

        public static KitAddonEnvironment Current()
        {
            KitManifest installed = KitInstall.Load(out _, out _);
            return new KitAddonEnvironment
            {
                kitVersion = installed == null ? null : installed.version,
                unityVersion = Application.unityVersion,
                defines = new HashSet<string>(EditorUserBuildSettings.activeScriptCompilationDefines),
                assemblies = new HashSet<string>(CompilationPipeline.GetAssemblies().Select(a => a.name)
                    .Concat(CompilationPipeline.GetPrecompiledAssemblyNames().Select(Path.GetFileNameWithoutExtension))),
            };
        }
    }

    /// <summary>One requirement the project does not meet.</summary>
    public class KitAddonProblem
    {
        /// <summary>"Open MMORPG 1.6.9 or later (this project has 1.6.0)".</summary>
        public string message;
        /// <summary>Where to get what is missing, or null.</summary>
        public string url;
        /// <summary>Updating the kit is what it takes.</summary>
        public bool kit;
    }

    /// <summary>
    /// What an addon needs, from "requires" in its package.json. Every part is optional:
    /// <code>
    /// "requires": {
    ///   "kit": "1.6.9",
    ///   "unity": "6000.3",
    ///   "defines": ["DISABLE_ADDRESSABLES"],
    ///   "products": [{"name": "UMA 3", "assembly": "UMA_Core", "url": "https://..."}]
    /// }
    /// </code>
    /// A product is something the kit does not include, recognised by the name of one of its assemblies.
    /// </summary>
    public class KitAddonRequirements
    {
        public class Product
        {
            public string name;
            public string assembly;
            public string url;
        }

        public string kit;
        public string unity;
        public List<string> defines = new List<string>();
        public List<Product> products = new List<Product>();

        /// <summary>Never null. A part that is not as described is left out: a mistake in a package.json must not hide the addon.</summary>
        public static KitAddonRequirements Of(JObject packageJson)
        {
            var requires = new KitAddonRequirements();
            if (!(packageJson["requires"] is JObject json))
                return requires;
            requires.kit = Text(json["kit"]);
            requires.unity = Text(json["unity"]);
            if (json["defines"] is JArray defines)
                requires.defines = defines.Select(Text).Where(d => d != null).ToList();
            if (json["products"] is JArray products)
            {
                foreach (JObject product in products.OfType<JObject>())
                {
                    string assembly = Text(product["assembly"]);
                    if (assembly != null)
                        requires.products.Add(new Product { name = Text(product["name"]) ?? assembly, assembly = assembly, url = WebUrl(Text(product["url"])) });
                }
            }
            return requires;
        }

        public List<KitAddonProblem> Unmet(KitAddonEnvironment project)
        {
            var unmet = new List<KitAddonProblem>();
            // Compare gives null for a version it cannot read, such as a test build's: that is not known to be too old.
            if (kit != null && KitVersion.Compare(project.kitVersion, kit) < 0)
                unmet.Add(new KitAddonProblem { kit = true, message = "Open MMORPG " + kit + " or later (this project has " + project.kitVersion + ")" });
            if (unity != null && !KitUpdater.UnityIsAtLeast(project.unityVersion, unity))
                unmet.Add(new KitAddonProblem { message = "Unity " + unity + " or later (this is " + project.unityVersion + ")" });
            foreach (Product product in products.Where(p => !project.assemblies.Contains(p.assembly)))
                unmet.Add(new KitAddonProblem { message = product.name + ", which is not in this project", url = product.url });
            foreach (string define in defines.Where(d => !project.defines.Contains(d)))
                unmet.Add(new KitAddonProblem { message = "the scripting define " + define + " (Project Settings > Player > Scripting Define Symbols)" });
            return unmet;
        }

        private static string Text(JToken token)
        {
            string text = token != null && token.Type == JTokenType.String ? ((string)token).Trim() : null;
            return string.IsNullOrEmpty(text) ? null : text;
        }

        /// <summary>The addon's author chose the link, and the window opens it: web pages only.</summary>
        private static string WebUrl(string url)
        {
            return url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : null;
        }
    }

    /// <summary>An addon in the catalogue, and the copy of it in the project.</summary>
    public class KitAddon
    {
        public string name;
        public string guid;
        /// <summary>The newest version.</summary>
        public string version;
        public KitAddonRequirements requires;
        /// <summary>The installed copy's folder, relative to the project; null when it is not installed.</summary>
        public string folder;
        public string installedVersion;

        public bool Outdated { get { return folder != null && installedVersion != version; } }

        /// <returns>Null when it lacks what identifies an addon.</returns>
        public static KitAddon Parse(string packageJson)
        {
            JObject json = JObject.Parse(packageJson);
            var addon = new KitAddon
            {
                name = json["name"]?.ToString(), guid = json["guid"]?.ToString(), version = json["version"]?.ToString(),
                requires = KitAddonRequirements.Of(json),
            };
            return string.IsNullOrEmpty(addon.name) || string.IsNullOrEmpty(addon.guid) || string.IsNullOrEmpty(addon.version) ? null : addon;
        }
    }

    /// <summary>The addons the Addon Manager offers, for telling which of the project's need updating along with the kit.</summary>
    public static class KitAddonCatalog
    {
        public const string Url = "https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/manifest.json";
        /// <summary>Where the Addon Manager puts addons.</summary>
        public const string InstallFolder = "Assets/OpenMMORPG_addons";
        public const string ManagerMenu = "Tools/Open MMORPG/Develop/Addon Manager";

        /// <summary>The catalogue's addons that are in the project. One that cannot be read is left out.</summary>
        public static List<KitAddon> Installed()
        {
            var urls = JsonConvert.DeserializeObject<List<string>>(GitHubKitSource.Run(() => GitHubKitSource.GetTextAsync(Url)));
            var addons = new KitAddon[urls.Count];
            KitDownloads.Run(Enumerable.Range(0, urls.Count).ToList(), async (i, cancel) =>
            {
                try
                {
                    addons[i] = KitAddon.Parse(await GitHubKitSource.GetTextAsync(urls[i]).ConfigureAwait(false));
                }
                catch (Exception)
                {
                    // The others are still worth showing.
                }
            });
            foreach (KitAddon addon in addons.Where(a => a != null))
                Locate(addon);
            return addons.Where(a => a != null && a.folder != null).OrderBy(a => a.name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>An addon carries a file named after its GUID, in which the Addon Manager writes the version it installed.</summary>
        private static void Locate(KitAddon addon)
        {
            foreach (string found in AssetDatabase.FindAssets(addon.guid))
            {
                string marker = AssetDatabase.GUIDToAssetPath(found);
                if (Path.GetFileNameWithoutExtension(marker) != addon.guid || !File.Exists(KitPath.Disk(marker)))
                    continue;
                addon.folder = Path.GetDirectoryName(marker).Replace('\\', '/');
                addon.installedVersion = File.ReadAllText(KitPath.Disk(marker)).Trim();
                return;
            }
        }

        /// <summary>The addon a project file belongs to, by name, or null. One the catalogue does not list goes by its folder.</summary>
        /// <param name="folders">The installed addons' folders to their names.</param>
        public static string OwnerOf(string projectPath, IDictionary<string, string> folders)
        {
            string path = projectPath.Replace('\\', '/');
            foreach (var folder in folders.OrderByDescending(f => f.Key.Length))
            {
                if (path.StartsWith(folder.Key + "/", StringComparison.OrdinalIgnoreCase))
                    return folder.Value;
            }
            if (!path.StartsWith(InstallFolder + "/", StringComparison.OrdinalIgnoreCase))
                return null;
            // <category>/<addon>/...
            string[] parts = path.Substring(InstallFolder.Length + 1).Split('/');
            return parts.Length > 2 ? parts[1] : parts[0];
        }
    }
}
