"""Pack the blank project that Tools > Open MMORPG > Create Blank Project makes, and check it.

Its files are in Tools~/BlankProject, as Unity saved them. The kit ships them as
Tools/Install/OpenMMORPG_BlankProject.zip, because Unity would import a loose copy as part of the
kit, and the exported package leaves out folders whose name ends in ~.

usage:
  blank_project.py build [--repo <kit root>]   write the archive
  blank_project.py check [--repo <kit root>]   fail if:
      * the archive isn't what Tools~/BlankProject holds
      * a file has no .meta, or a .meta no file
      * something refers to an asset that is neither in it nor in the kit, such as a script that
        was removed, or to one in Demo, which a game made from it must not need

Needs no Unity. After changing files, run build and commit the archive with them.
"""
import argparse
import os
import re
import sys
import zipfile

SOURCE = "Tools~/BlankProject"
ARCHIVE = "Tools/Install/OpenMMORPG_BlankProject.zip"
GUID = re.compile(rb"(?<![0-9a-f])[0-9a-f]{32}(?![0-9a-f])")
META_GUID = re.compile(rb"^guid: ([0-9a-f]{32})", re.M)

# Assets of Unity's own packages that it may use.
PACKAGE_ASSETS = {
    "7a5ac11cc976e418e8d13136b07e1f52",  # com.unity.ai.navigation/Runtime/NavMeshSurface.cs
    "d0353a89b1f911e48b9e16bdc9f2e058",  # com.unity.render-pipelines.universal/Editor/AssetVersion.cs
    "a79441f348de89743a2939f4d699eac1",  # com.unity.render-pipelines.universal/Runtime/UniversalAdditionalCameraData.cs
    "933532a4fcc9baf4fa0491de14d08ed7",  # com.unity.render-pipelines.universal/Shaders/Lit.shader
    "4e29b1a8efbd4b44bb3f3716e73f07ff",  # com.unity.ugui/Runtime/UGUI/UI/Core/Button.cs
    "dc42784cf147c0c48a680349fa168899",  # com.unity.ugui/Runtime/UGUI/UI/Core/GraphicRaycaster.cs
    "fe87c0e1cc204ed48ad3b37840f39efc",  # com.unity.ugui/Runtime/UGUI/UI/Core/Image.cs
    "d199490a83bb2b844b9695cbf13b01ef",  # com.unity.ugui/Runtime/UGUI/UI/Core/InputField.cs
    "0cd44c1031e13a943bb63640046fad76",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/CanvasScaler.cs
    "3245ec927659c4140ac4f8d17403cc18",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/ContentSizeFitter.cs
    "8a8695521f0d02e499659fee002a26c2",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/GridLayoutGroup.cs
    "30649d3a9faa99c48a7b1166b86bf2a0",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/HorizontalLayoutGroup.cs
    "306cc8c2b49d7114eaa3623786fc2126",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/LayoutElement.cs
    "59f8146938fff824cb5fd77236b75775",  # com.unity.ugui/Runtime/UGUI/UI/Core/Layout/VerticalLayoutGroup.cs
    "31a19414c41e5ae4aae2af33fee712f6",  # com.unity.ugui/Runtime/UGUI/UI/Core/Mask.cs
    "3312d7739989d2b4e91e6319e9a96d76",  # com.unity.ugui/Runtime/UGUI/UI/Core/RectMask2D.cs
    "1aa08ab6e0800fa44ae55d278d1423e3",  # com.unity.ugui/Runtime/UGUI/UI/Core/ScrollRect.cs
    "2a4db7a114972834c8e4117be1d82ba3",  # com.unity.ugui/Runtime/UGUI/UI/Core/Scrollbar.cs
    "67db9e8f0e2ae9c40bc1e2b64352a6b4",  # com.unity.ugui/Runtime/UGUI/UI/Core/Slider.cs
    "5f7201a12d95ffc409449d95f23cf332",  # com.unity.ugui/Runtime/UGUI/UI/Core/Text.cs
    "9085046f02f69544eb97fd06b6048fe2",  # com.unity.ugui/Runtime/UGUI/UI/Core/Toggle.cs
    "2fafe2cfe61f6974895a912c3755e8f1",  # com.unity.ugui/Runtime/UGUI/UI/Core/ToggleGroup.cs
    "e19747de3f5aca642ab2be37e372fb86",  # com.unity.ugui/Runtime/UGUI/UI/Core/VertexModifiers/Outline.cs
    "cfabb0440166ab443bba8876756fdfa9",  # com.unity.ugui/Runtime/UGUI/UI/Core/VertexModifiers/Shadow.cs
}
# Unity's built-in assets, and the ID it gives every sprite of a texture that holds one.
BUILT_IN = re.compile(r"0000000000000000[0-9a-f]0{15}|5e97eb03825dee720800000000000000")


def is_binary(data):
    return b"\x00" in data


def source_files(repo):
    """Path in the archive -> contents, text with LF line ends whatever the checkout has."""
    root = os.path.join(repo, SOURCE)
    files = {}
    for folder, _, names in os.walk(root):
        for name in names:
            path = os.path.join(folder, name)
            with open(path, "rb") as f:
                data = f.read()
            files[os.path.relpath(path, root).replace("\\", "/")] = data if is_binary(data) else data.replace(b"\r\n", b"\n")
    if not files:
        raise SystemExit(f"no files in {root}")
    return files


def build(repo):
    files = source_files(repo)
    with zipfile.ZipFile(os.path.join(repo, ARCHIVE), "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name in sorted(files):
            # A fixed date, so that the same files always make the same archive.
            z.writestr(zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0)), files[name], zipfile.ZIP_DEFLATED, 9)
    print(f"{ARCHIVE}: {len(files)} files, {os.path.getsize(os.path.join(repo, ARCHIVE)) // 1024} KB")
    return 0


def kit_guids(repo):
    """GUID -> path of every asset of the kit."""
    guids = {}
    for folder, folders, names in os.walk(repo):
        folders[:] = [f for f in folders if not f.endswith("~") and not f.startswith(".")]
        for name in names:
            if name.endswith(".meta"):
                path = os.path.join(folder, name)
                with open(path, "rb") as f:
                    m = META_GUID.search(f.read(4096))
                if m:
                    guids[m[1].decode()] = os.path.relpath(path, repo).replace("\\", "/")[:-5]
    return guids


def check(repo):
    failures = []
    files = source_files(repo)

    try:
        with zipfile.ZipFile(os.path.join(repo, ARCHIVE)) as z:
            packed = {name: z.read(name) for name in z.namelist()}
    except (OSError, zipfile.BadZipFile) as e:
        packed = {}
        failures.append(f"cannot read {ARCHIVE}: {e}")
    differ = sorted(n for n in files.keys() | packed.keys() if files.get(n) != packed.get(n))
    if differ and packed:
        failures.append(f"{len(differ)} file(s) differ between {SOURCE} and the archive; run blank_project.py build:\n  "
                        + "\n  ".join(differ[:20]))

    metas = {n[:-5] for n in files if n.endswith(".meta")}
    assets = {n for n in files if not n.endswith(".meta")}
    folders = {"/".join(n.split("/")[:i]) for n in assets for i in range(1, n.count("/") + 1)}
    for n in sorted((assets | folders) - metas):
        failures.append(f"{n} has no .meta")
    for n in sorted(metas - assets - folders):
        failures.append(f"{n}.meta has no file")

    own = {}
    for n in sorted(files):
        if n.endswith(".meta"):
            guid = META_GUID.search(files[n])[1].decode()
            if guid in own:
                failures.append(f"{n} and {own[guid]} have the same GUID")
            own[guid] = n
    kit = kit_guids(repo)
    for guid in sorted(own.keys() & kit.keys()):
        failures.append(f"{own[guid]} has the GUID of the kit's {kit[guid]}")
    for n in sorted(files):
        if is_binary(files[n]):
            continue
        for guid in sorted({g.decode() for g in GUID.findall(files[n])}):
            if guid in own or guid in PACKAGE_ASSETS or BUILT_IN.fullmatch(guid):
                continue
            target = kit.get(guid)
            if target is None:
                failures.append(f"{n} refers to {guid}, which is not in the kit")
            elif target.startswith("Demo/"):
                failures.append(f"{n} refers to the demo's {target}")

    if failures:
        print("FAILED\n\n" + "\n".join(failures))
        return 1
    print(f"blank project: {len(assets)} files, the archive matches, every reference is in it or in the kit")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=("build", "check"))
    parser.add_argument("--repo", default=".")
    args = parser.parse_args()
    return build(args.repo) if args.command == "build" else check(args.repo)


if __name__ == "__main__":
    sys.exit(main())
