# GIMIMM

[简体中文](README.md) · **English**

GIMIMM is a Windows mod manager for GIMI. It manages the `Mods` folder in a GIMI workspace. You can browse and classify mods, import them in batches, enable or disable them, archive and restore them, and save several sets of enabled mods as presets.

[Quick start](#quick-start) · [Using GIMIMM](#using-gimimm) · [Data and recovery](#data-and-recovery) · [Build and publish from source](#build-and-publish-from-source) · [Maintenance and roadmap](#maintenance-and-roadmap)

## Quick start

1. Extract the release ZIP on Windows x64 and run `GIMIMM.exe`. The release includes the .NET runtime. For a source checkout, see [Build and publish from source](#build-and-publish-from-source).
2. Click the workspace path in the main window header and select the **GIMI root folder** containing `d3dx.ini`, for example `D:\GIMI`.
3. Select **All** in the sidebar to browse existing mods, or drop mod folders, ZIP, 7z, or RAR files onto the center pane to import them. 7z and RAR require a working copy of 7-Zip.

Each direct subfolder of `Mods` is one managed mod. GIMIMM toggles mods by adding or removing the `disabled-` prefix, so the workspace needs standard GIMI loading rules. In the `[Include]` section of `d3dx.ini`, GIMIMM checks for exactly one `include_recursive = Mods` entry and an `exclude_recursive = DISABLED*` entry. The only additional recursive exclusion allowed is `desktop.ini`.

## Using GIMIMM

### Browse and organize

- The sidebar contains categories and favorites. Characters, outfits, and weapons open to a grid of object cards. Select a card to see its mods. Cards show the mod count and the description of the enabled mod. Filter by status and object attributes, collapse individual filter groups, and return to the same filters and scroll position.
- Mod lists include both workspace folders and archives. Favorites come first, followed by enabled, disabled, and archived items within each group. Items with the same status sort by name in the current UI language. A workspace copy and archive with the same name count as one mod, and the details pane lets you jump between them.
- The mod identifier is the full name with the `disabled-` prefix removed. When you classify or edit a mod, the app saves the stable object or category ID before the first underscore and the description after it. For example, `disabled-Amber_Night_Outfit` displays as “Amber Night Outfit.” Existing names can still be matched by object names and category aliases. Unrecognized prefixes go to Unclassified.
- The mod editor lets you change the category, object, and description. It can also rename a matching archive. Descriptions are limited to 100 characters. Letters and digits are preserved, and other characters become underscore separators. The folder name determines the category. INI anchor hashes suggest possible character, outfit, or weapon matches.

### Import, toggle, and preview

- Select files from the header or drop multiple archives and mod folders onto the center pane. Each archive imports as one mod. During import, you can edit the mod information, select a suggested hash match to fill in its classification, or skip editing and import it disabled under Unclassified. Canceling stops the remaining imports and keeps completed items.
- Each character, outfit, and weapon can have one enabled mod of its own. Enabling a new mod automatically disables the previously enabled mod for that object. Double-click a workspace mod to toggle it. You can turn this shortcut off in Settings.
- Multi-select keeps your selection when you switch categories. Select All and Invert Selection apply to the current list. Batch results show what changed and why items were skipped.
- Details show the path, size, hash matches, and whether the mod contains `merged.ini`. For workspace mods, INI checks cover the root through three subfolder levels. Drop an image onto the details pane or press `Ctrl+V` to add a preview to the selected workspace mod. You can switch images, zoom with the wheel, and pan. Unavailable images fall back to the GIMIMM logo.

### Archive and restore

| Action | Result |
| --- | --- |
| Archive | Packs the mod into a ZIP or 7z file, verifies it, then removes the workspace copy. The archive name omits `disabled-`. |
| Restore | Creates a disabled copy in the workspace and keeps the archive. |
| Delete | Permanently deletes the selected workspace mod or archive. GIMIMM suggests archiving workspace mods before deleting them. |

The default location is the current workspace's `Archive` subfolder, shown as `GIMI/Archive` in the UI. If you specify a custom path in Settings, it stays fixed when you switch workspaces. The first archive defaults to ZIP. After that, single and batch operations share the last confirmed format.

The bottom message bar shows progress during imports, archiving, and restores. Use the interrupt button to cancel uncommitted items and clean up staged files. Completed items stay in place, and any commit already in progress finishes safely.

### Presets, favorites, and settings

- Use the header to save the current enabled set, or create, edit, and apply presets. A preset stores the identifiers of mods to enable. Applying it enables available members, disables visible enabled mods outside the preset, and reports archived or missing members. An empty preset disables every visible mod. A nonempty preset with no available members preserves the current state.
- When opening or applying a preset, GIMIMM can use the operation history to find renamed mods and repair missing references. The editor lets you search for and add members, remove existing ones, and see which are archived or missing.
- The interface uses Material 3 styling. Choose Light, Dark, or System for the theme and Simplified Chinese, English, or System for the UI language. System language falls back to English outside Chinese locales. Settings also include hiding empty categories or objects and resetting the window layout.
- Operation History is available under Settings. Search and expand tasks to see their results. When a bottom-bar message has a history entry, **Details** opens that entry. Additions, removals, and renames of direct `Mods` subfolders in File Explorer update the list automatically. After editing INI or asset files, refresh or select another mod and come back to reload the details.

## Data and recovery

| Location | Contents |
| --- | --- |
| `<GIMI root>\.GIMIMM` | Workspace identifier, with a format version and checksum. Keep this file when moving the workspace. |
| `%LOCALAPPDATA%\GIMIMM\session.json` | Global preferences, window and column layout, last workspace, and custom archive path. |
| `%LOCALAPPDATA%\GIMIMM\Workspaces\<ID>\` | Its `Profiles`, mod favorites, object favorites, sensitive marks, and operation history. |
| `%LOCALAPPDATA%\GIMIMM\temp\` | Temporary locks and transaction records used to recover interrupted file operations. |

If the marker is missing or fails validation, GIMIMM creates a new identifier and uses a new local workspace data folder. To back up your mods and preferences, keep the workspace including `.GIMIMM`, the archives, and the corresponding local `Workspaces\<ID>` folder. Reopen or refresh a workspace to retry an incomplete transaction. Operation History shows the result. Recover permanently deleted files from your own backup.

## Build and publish from source

GIMIMM uses C#, WPF, and .NET 10. Install the **.NET 10 SDK** on Windows and run this command from the repository root:

```powershell
dotnet run --project .\GIMIMM.csproj
```

Git ignores the directories below. Supply their contents in a fresh checkout as needed:

| Directory | Setup |
| --- | --- |
| `tools/7zip/` | Before publishing, add Windows x64 `7z.exe`, the matching `7z.dll`, `License.txt`, `copying.txt`, and `NOTICE.txt`. ZIP import and archiving work without 7-Zip. [7-Zip](https://www.7-zip.org/) |
| `Resources/ObjectArt/` | Optional object card images. Run the image script before building, or provide `<object ID>.png` in the appropriate category folder. Missing art falls back to the built-in logo. |
| `Resources/IdleImages/` | Optional PNGs for the idle details pane. Add them before building. The pane falls back to the built-in logo when no images are present. |

Publish the self-contained Windows x64 folder with 7-Zip and package the entire folder as a ZIP.

```powershell
dotnet publish .\GIMIMM.csproj -c Release -r win-x64 --self-contained true -o .\bin\publish\win-x64
Compress-Archive -Path .\bin\publish\win-x64 -DestinationPath .\bin\publish\GIMIMM-win-x64.zip -Force
```

The publish folder contains `GIMIMM.exe`, the runtime, the English and Chinese UI resources, and `tools/7zip`. The application assembly embeds the classification, catalog, anchors, and any idle images and card art present at build time. Upload the ZIP to GitHub Releases and include the third-party notices and matching source link in the release notes.

## Maintenance and roadmap

| Area | Location |
| --- | --- |
| Categories, localized names, and filter options | [Classification.json](Resources/Data/Classification.json) |
| Characters, outfits, weapons, and attributes | [ObjectCatalog.json](Resources/Data/ObjectCatalog.json) |
| INI anchors grouped by object ID | [ModelAnchorIndex.json](Resources/Data/ModelAnchorIndex.json) |
| Neutral English and Simplified Chinese UI strings | [Strings.resx](Localization/Strings.resx) · [Strings.zh-CN.resx](Localization/Strings.zh-CN.resx) |
| HoYoWiki catalog and card image update scripts | [Catalog updater](tools/ObjectCatalogAndArt/update_object_catalog.ps1) · [Image updater](tools/ObjectCatalogAndArt/fetch_wiki_images.ps1) |

Run the following PowerShell scripts from the repository root. The catalog updater preserves the three base entries for Aether, Lumine, and Paimon, and updates names and attributes for other objects. The art updater reads the current catalog and only downloads missing images.

```powershell
.\tools\ObjectCatalogAndArt\update_object_catalog.ps1
.\tools\ObjectCatalogAndArt\fetch_wiki_images.ps1
```

| Priority | Planned work |
| --- | --- |
| High | Expand file-operation regression tests for cross-drive operations, locked files, damaged archives, and interrupted transactions. Add free-space checks and retries for failed batch imports. |
| Medium | Add batch organization for unclassified mods, workspace configuration backups, archive health checks, and local overrides for aliases and anchors. |
| Medium | Improve incremental refreshes, first-pass card scrolling, and long history queries in large libraries. Evaluate smaller card images. |
| As needed | Add INI load conflict diagnostics, hotkey and parameter presets, and mod source and version tracking. |

Performance work so far includes recycling card rows, decoding images in the background, batching large list updates, and scanning for archive conflicts once per preflight. In previous isolated Release measurements, median selection inversion for 1,250 entries fell from 507 ms to 9.2 ms, and the first-drag update P95 for 129 character cards fell from 176 ms to 51 ms. Fast dragging can still produce long frames.

Keep both README versions in sync when UI behavior or file operations change. The UI uses [MaterialDesignInXamlToolkit](https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit).
