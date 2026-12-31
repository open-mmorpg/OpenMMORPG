# OpenMMORPG Addon Manager

<img width="64" height="64" alt="image" src="https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/images/LogoIcon.png" />

**Addon Manager** is a custom Unity Editor window designed for [**OpenMMORPG**](https://github.com/open-mmorpg/OpenMMORPG) that provides a clean, professional interface for discovering, installing, and managing addons.

It functions as a private, curated "addon marketplace" directly inside the Unity Editor, making it easy to browse and install community or official addons without leaving your project.

## Features

<img width="260" height="475" alt="image" src="https://github.com/user-attachments/assets/94e477b5-09a7-4e3d-9af1-e3d2e8b07777" />

- **Dynamic Addon Discovery**
  - Addons are loaded from a central [manifest.json](https://github.com/open-mmorpg/open-mmorpg-addon-manager/blob/master/manifest.json)
  - Shows updates available to installed addons
  - Clean, Unity Package Manager-inspired layout

- **Smart Filtering**
  - Category
  - Publisher (Core <img width="16" height="16" alt="image" src="https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/images/CoreBadge.png" /> or Community)
  - Status (All, Installed <img width="16" height="16" alt="image" src="https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/images/CheckIcon.png" />, Update Available <img width="16" height="16" alt="image" src="https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/images/UpdateIcon.png" />, Not Installed)
  - Recency (Anytime, This week <img width="16" height="16" alt="image" src="https://raw.githubusercontent.com/open-mmorpg/open-mmorpg-addon-manager/refs/heads/master/images/NewBadge.png" />, This month)

- **Clean Project Structure**
  - Addons saved to OpenMMORPG_addons folder, organized by category

- **Requirement Checks**
  - Says before installing when an addon needs a newer kit or Unity, another product or a scripting define that the project does not have (see `requires` below).
  - An addon is downloaded before the installed version is moved to the trash, so a failed download changes nothing.

## Contributing Addons (Easy Way)

**NEW**
[Addon Packager](https://github.com/open-mmorpg/open-mmorpg-addons/tree/master/AddonPackager) is a custom Unity Editor tool designed for OpenMMORPG community contributions. It simplifies the process of packaging your addons by:

- Exporting your addon folder as a .unitypackage with the required guid file
- Automatically generating a properly formatted package.json manifest

This makes it incredibly easy to share your addons with the OpenMMORPG community. You can install Addon Packager directly from Addon Manager.

## Contributing Addons (Hard Way)

To prepare your addon:

- Bundle your assets as a .unitypackage with a guid file (*do not include the Assets folder!*)
  - The guid file should have a filename unique to the project. We recommend [GuidGenerator](https://guidgenerator.com/) to create one.
  -  `touch your-guid-id` at the command line so there is no extension (Windows equivalent: `echo.> your-guid-id`).
- Add a OpenMMORPG compatible package.json with required fields (see below)
- Host on a public github repository
- Share your raw package.json URL on Discord
  - The raw URL links directly to the package.json content and should look like this: `https://raw.githubusercontent.com/<owner>/<repo>/refs/heads/main/package.json`

### OpenMMORPG Compatible package.json

Each addon repository must have a OpenMMORPG compatible package.json with these required fields:

- name (displayed in Addon Manager and used for addon folder name)
- guid (must be unique to the project and match guid filename in the unitypackage)
- author (format: string or object {"name": "yourname", "url": "yoururl"})
- version
- updateDate (format: "YYYY-MM-DD")
- packageUrl (link to the unitypackage, you can use either a release package or raw/refs/head)

Optional, but recommended:

- category (must match one of the approved categories below)
- description (supports \n for line breaks)
- screenshot (filename of screenshot file in repo at same root as package.json, e.g. screenshot.png)

Optional:

- patchFile (filename of patch file in repo at same root as package.json, e.g. myaddon.patch)
- dependencies (array of other addon guids, e.g. ["xxx", "yyy"])
- requires (what the project must have for the addon to compile; every part is optional)

```json
"requires": {
  "kit": "1.6.9",
  "unity": "6000.3",
  "defines": ["DISABLE_ADDRESSABLES"],
  "products": [
    {"name": "UMA 3", "assembly": "UMA_Core", "url": "https://github.com/umasteeringgroup/UMA"}
  ]
}
```

`kit` and `unity` are the lowest versions that work. A product is anything the kit does not include, found by the name of one of its assemblies (without `.dll`); `url` is where to get it, starting with `https://`. State the kit version here rather than only in the description: the Addon Manager warns about it, and the kit's updater uses it. Addon Packager does not write `requires` yet, so add it to the package.json by hand.

A valid example package.json is [available here](https://github.com/open-mmorpg/open-mmorpg-addon-manager/blob/master/example-package.json).

### Approved Categories

Only these categories appear in the filter dropdown:

- Demo
- Characters
- Monsters
- NPCs
- Combat
- Economy
- Items
- Gameplay
- UI
- MMO
- Integration
- Tools

Any other category value will be treated as "Uncategorized" and hidden from filters.
