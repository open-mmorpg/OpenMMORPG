# Release tooling

Ignored by Unity because of the trailing `~`, and excluded from the exported
package, so nothing here ships to users.

The [Makefile](../Makefile) at the kit root has shortcuts for the commands below: run
`make` there to list them, `make check` to run what CI runs. It sits where Unity imports
it, so it has a `.meta`, and the builder leaves it out of the package.

`build_unitypackage.py` writes a `.unitypackage` without opening the editor. The
[Asset Store package workflow](../.github/workflows/asset-store-package.yml) runs it
on every `v*` tag:

```sh
python "Tools~/build_unitypackage.py" kit . Assets/OpenMMORPG OpenMMORPG.unitypackage --deps "Tools~/dependencies.json"
```

`dependencies.json` lists the Unity packages the kit compiles against. The builder
embeds them in the archive as a Package Manager manifest, so importing the package
adds them to the project.

## Kit manifest

Every kit archive carries `Tools/Install/KitManifest.json`: each file and folder it
ships, keyed by GUID, with its path, a SHA-1 of its contents and of its `.meta`, and
its size. Text files are hashed with CRLF read as LF, the same rule as `pipelines.json`,
so a Windows checkout matches the archive. An installed kit keeps the manifest of the
release it came from, which is what lets an updater tell the files that changed upstream
from the files the user has edited. The manifest is generated, never committed; the
builder skips a copy left in the tree by an imported release.

`--version` names the release in the manifest (`v1.1.5` becomes version `1.1.5`, tag
`v1.1.5`; anything else is a test build with no tag), and `--manifest-out` also writes
it beside the archive. The release workflow does both:

```sh
python "Tools~/build_unitypackage.py" kit . Assets/OpenMMORPG OpenMMORPG.unitypackage --deps "Tools~/dependencies.json" --version v1.1.5 --manifest-out kit-manifest.json
```

## Cutting a release

`CHANGELOG.md` collects what changed under `## Unreleased`. Before tagging, merge a pull request
that renames that heading to `## X.Y.Z (date)` and adds anything it lacks, because the tag can't
be moved to a later commit.

1. With `master` checked out, clean and level with `origin/master`, run
   `make release patch` (or `minor`, `major`) from the kit root, or
   `python "Tools~/release.py" patch` without make. It bumps the newest `vX.Y.Z` tag, runs
   the release checks, asks before tagging, then opens your editor on the tag message: write
   the changelog under the `Open MMORPG X.Y.Z` heading (the commits since the last release
   are listed as comments), save, and it pushes the annotated tag. An empty message cancels.
   `NOTES=<file>` (`--notes`) takes the message from a file instead, and `DRY_RUN=1`
   (`--dry-run`) stops after the checks.
2. The workflow builds the archive, checks it, and publishes a GitHub **pre-release** with
   `OpenMMORPG-v1.1.0.unitypackage` and `kit-manifest.json` attached. A pre-release is not
   what the repository's latest-release link points at, and installed kits do not announce
   it (the updater window lists it, marked pre-release), so users are not offered it yet.
3. Check it: import the archive into a fresh project, or compare an installed kit against
   it from Tools > Open MMORPG > Update > Check for Updates.
4. When it is good, make it the official release with
   `gh release edit v1.1.0 --prerelease=false --latest`, or on GitHub edit the release,
   untick "Set as a pre-release", tick "Set as the latest release" and update it. When it
   is not, leave it as a pre-release, fix master and release the next patch version. Don't
   delete it to tag again: the repository has immutable releases on, so the tag name of a
   deleted release can never be used again.
5. Upload that archive to the Asset Store through Unity's Asset Store Tools.

To rehearse without publishing, run the workflow by hand from the Actions tab. It
builds and verifies the same archive and leaves it on the run as an artifact.

## Project settings

`ProjectSettings/` holds the sanitised settings the kit expects. Rebuild the archive
the kit ships after changing them:

```sh
python "Tools~/build_unitypackage.py" settings "Tools~/ProjectSettings" "Tools/Install/OpenMMORPG_Settings.unitypackage"
```

That archive travels inside the kit, and `Tools > Open MMORPG > Install > Import
Project Settings` imports it. Keep project specific values out of
`ProjectSettings.asset`, namely `productName`, `cloudProjectId`, `organizationId`,
`projectName`, `metroPackageName` and `metroApplicationDescription`.

## Render pipeline packs

The kit is URP; its HDRP version travels inside it as an archive, with a URP one to switch back, and
an editor window installs the one that matches the project. `pipeline_packs.py` builds those archives
from a converted copy of the project and checks them. How it works, and what to do when a
pipeline-specific file changes, is in [`pipelines/README.md`](pipelines/README.md).

```sh
python "Tools~/pipeline_packs.py" build --repo . --hdrp "<HDRP project>/Assets/OpenMMORPG"
python "Tools~/pipeline_packs.py" check --repo .
```

## Blank project

`Tools > Open MMORPG > Create Blank Project` unpacks `Tools/Install/OpenMMORPG_BlankProject.zip`
into a new folder. That archive is made from `BlankProject/`, which holds the game as Unity saved
it, with `BLANKNAME` and `BLANKTITLE` where its name goes. To change it:

1. Copy `Tools~/BlankProject` to `Assets/BlankProject` in a project that has the kit and renders
   with URP, metas included.
2. Change it in the editor. Use nothing from `Demo`, and leave the two names as they are.
3. Copy it back over `Tools~/BlankProject`, delete the copy in `Assets`, and pack it:

```sh
python "Tools~/blank_project.py" build
python "Tools~/blank_project.py" check
```

`check` fails when the archive and the folder differ, or when something refers to an asset that is
in neither the game nor the kit. Assets of Unity's own packages are listed in the script, so add
the ones you start to use. `BlankProjectTests` makes a game from the archive in Unity and checks it.

## Checks

[Checks](../.github/workflows/checks.yml) runs on every push and pull request, needs no
Unity install, and finishes in seconds. Run the same checks locally before pushing, with
`make check` from the kit root or by hand:

```sh
python "Tools~/check_repo.py" .
python "Tools~/pipeline_packs.py" check --repo .
python "Tools~/blank_project.py" check --repo .
mkdir -p "Tools~/build"
python "Tools~/build_unitypackage.py" kit . Assets/OpenMMORPG "Tools~/build/OpenMMORPG.unitypackage" --deps "Tools~/dependencies.json"
python "Tools~/check_package.py" "Tools~/build/OpenMMORPG.unitypackage"
```

The archive goes in `Tools~/build`, which git ignores. Built at the kit root instead, it would be
imported by the Unity project around the checkout.

`check_repo.py` catches an asset with no `.meta`, which the exporter skips so the file
silently never ships, plus orphan `.meta` files, duplicate GUIDs, names differing only
in case, a `ThirdParty` component missing from `Third-Party Notices.txt`, and two things
Asset Store review rejects: a model (other than a collision mesh) with no prefab in a
`Prefabs` folder, and a script that declares a type outside a namespace. Give a new model a
prefab, and one more per material variation (skin) the kit uses, e.g.
`Demo/Art/Characters/Prefabs/Outfits/Female_Ranger_Body_Bandit.prefab`.

`check_package.py` inspects a built archive: everything under `Assets/OpenMMORPG`, no
build tooling (`Tools~`, the root `Makefile`) or CI config inside, no licence file (the Asset Store EULA covers the package, so
the builder leaves every `LICENSE` out; the repository keeps them, and `Third-Party Notices.txt`
reproduces the bundled components' licences), the notices, project settings archive and
settings menu item all present, the blank project with its menu item, the render pipeline installer with its manifest and both
pipelines' archives, and URP among the embedded dependencies (the kit's own files are the URP
version, so it needs URP to compile before the installer has run), and a kit manifest
that lists every entry with the hashes recomputed from the archive. The release
workflow runs the same script, so a tag build cannot pass looser rules than a push.

## Tests

`run_tests.py` runs the kit's tests in Unity batch mode, in a clean project that holds only
the kit:

```sh
python "Tools~/run_tests.py"
python "Tools~/run_tests.py" --category "Logic;Harnessed"
python "Tools~/run_tests.py" --filter SQLiteCharacterTests
```

The project starts as Unity's default new project, with the packages in `dependencies.json`
(plus the test framework) merged in and the settings from `ProjectSettings/`, as an Asset
Store user's would. That makes every run a
clean-project compile check as well: a dependency missing from `dependencies.json` fails
here first. The kit is mirrored into the project rather than linked, so the run can never
write into your checkout, and it works while your own editor is open.

The manifest is made for the editor that runs the tests, from the package data it ships
(`Data/Resources/PackageManager` in its install folder). The project gets the built-in modules
that editor gives a new project, and modules it does not ship are taken out: Unity 6.0 has no
`adaptiveperformance` or `vectorgraphics` module, and Unity 6.5 and later have no `vr`. The
versions in `dependencies.json` are minimums. Where the editor needs a newer version it gets
the editor's minimum (on Unity 7, Addressables 5.0.0, Collections 7.0.0 and URP 17.7.0, among
others), and a version already in the manifest is never lowered, so a project Unity has
upgraded stays upgraded on later runs. Each run lists the packages it uses above
`dependencies.json`.

The project is kept between runs, in `%LOCALAPPDATA%\OpenMMORPG\TestProject` on Windows and
`~/.cache/OpenMMORPG/TestProject` elsewhere (`--project` picks another folder). The first run
imports the whole kit and takes a while; later runs import only what changed. Unity is
`--unity`, else `UNITY_EXE`, else the newest Unity Hub install. A newer editor can reuse a
project an older one made, but not the other way round, since versions are never lowered:
give each editor version you go back to its own `--project`. The exit status is 0 when
every test passed, 1 when one failed and 2 when the run did not finish (package and compile
errors are printed from the log). Where tests go and the helpers they use are in
[`Tests/README.md`](../Tests/README.md).

The [Tests](../.github/workflows/tests.yml) workflow runs the same suite on GitHub for every pull
request and every push to `master`. It builds the project with
`run_tests.py --prepare-only` and runs Unity through GameCI's `unity-test-runner`. Without
`--unity` or `UNITY_EXE` (the runner has no editor; GameCI brings its own), `--prepare-only`
adds only the built-in modules every supported editor gives a new project and keeps the kit's
versions, and Unity raises what it needs when it first opens the project. The workflow needs
a Unity licence in the repository secrets: `UNITY_LICENSE` (the contents of `Unity_lic.ulf`),
`UNITY_EMAIL` and `UNITY_PASSWORD`. Without them the job is skipped with a notice rather than
failing.
