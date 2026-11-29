# RyreapPackBuilder

Turns a folder of assets (images, audio, text…) into a pack that Ryreap Mod Loader's **Install pack** accepts:
a `pack.json` listing every file with its path, size and SHA-256, and a `<pack-id>-<version>.zip`.

Before writing anything, the tool installs the zip with Ryreap's own installer into a throwaway folder.
If the installer would reject it, the build fails with the reason and nothing is written.

## Usage

```
RyreapPackBuilder <sourceFolder> --id <pack-id> --name "<name>" --version <x.y.z>
                  [--author "<name>"] [--game-build 15313450] [--out <folder>] [--settings <file.json>]
```

| Option | Meaning |
|---|---|
| `<sourceFolder>` | Folder whose files go into the pack (subfolders included). |
| `--id` | Pack id: letters, numbers, `.`, `_`, `-` only, and not only dots. Example: `ryn.blue-skins`. |
| `--name` | Display name shown in Ryreap. |
| `--version` | `x.y.z`, e.g. `1.0.0`. |
| `--author` | Optional author name. |
| `--game-build` | Target game build. Default `15313450`. |
| `--out` | Where to write `pack.json` and the `.zip`. Default: the current folder. |
| `--settings` | Optional JSON file with `"settings"` and/or `"keybinds"` arrays to add to the pack (see below). |

Exit codes: `0` built, `1` build failed (reason printed), `2` bad command line.

### What goes into the pack

- Every file under the source folder, sorted by path, with `/` separators. Building twice gives the same `pack.json`.
- **Skipped** (with a note): `pack.json` at the top of the source folder (it is regenerated), any `.zip`,
  hidden/system files and folders (including names starting with `.`), and the `--out` folder if it is inside the source.
- **Refused** (build fails): an empty folder, symbolic links or junctions, a `pack.json` in a subfolder, unreadable files,
  and anything executable. Packs are data-only, so `.exe`, `.dll`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.js`, `.msi` and
  similar script/program types are refused, as is any file that starts with a Windows (`MZ`) or Linux (`ELF`) program header
  whatever its name.

## Full example

Folder `C:\RyreapPacks\BlueSkins`:

```
BlueSkins\
  textures\blue-hat.png
  textures\blue-shirt.png
  sounds\click.wav
```

Build it (from the repository folder):

```powershell
dotnet run --project .\Tools\RyreapPackBuilder -- "C:\RyreapPacks\BlueSkins" --id ryn.blue-skins --name "Blue Skins" --version 1.0.0 --author "Ryn" --out "C:\RyreapPacks\out"
```

Output:

```
Built Blue Skins 1.0.0 (3 file(s)).
  C:\RyreapPacks\out\pack.json
  C:\RyreapPacks\out\ryn.blue-skins-1.0.0.zip
Self-check passed: the Ryreap installer accepts this pack.
```

`pack.json` looks like:

```json
{
  "id": "ryn.blue-skins",
  "name": "Blue Skins",
  "author": "Ryn",
  "version": "1.0.0",
  "gameBuild": "15313450",
  "files": [
    { "path": "sounds/click.wav", "sha256": "…64 hex characters…", "sizeBytes": 5120 },
    { "path": "textures/blue-hat.png", "sha256": "…", "sizeBytes": 20480 },
    { "path": "textures/blue-shirt.png", "sha256": "…", "sizeBytes": 18944 }
  ]
}
```

Then in Ryreap: **Install pack** → **Yes** (a .zip) → pick `ryn.blue-skins-1.0.0.zip`.

## Optional settings file

```json
{
  "settings": [
    { "id": "scale", "label": "Texture scale", "kind": "number", "minimum": 0.5, "maximum": 2, "step": 0.1, "defaultNumber": 1 },
    { "id": "glow", "label": "Glow", "kind": "toggle", "defaultBoolean": false },
    { "id": "theme", "label": "Theme", "kind": "choice", "defaultText": "mint",
      "options": [ { "value": "mint", "label": "Mint" }, { "value": "violet", "label": "Violet" } ] },
    { "id": "note", "label": "Note", "kind": "text", "defaultText": "" }
  ],
  "keybinds": [
    { "id": "toggle-key", "label": "Toggle key", "defaultText": "F8" }
  ]
}
```

Each entry is checked with the same rules Ryreap uses: `kind` must be `toggle`, `text`, `number`, `choice` or `keybind`
(entries in `"keybinds"` may leave it out), ids must be present and unique, number ranges and steps must make sense,
choices need unique option values, and every default must be a valid value. Entries are copied into `pack.json` exactly as written.

## Notes

- The tool references the Ryreap app project only to reuse the installer's own model and validation. Nothing is added to the app.
- It never reads or writes anything in the game or MeowNet folders, and it doesn't apply packs to the game.
