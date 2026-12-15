<div align="center">

# RPGX Archive

A personal archive tool for RPGX: download the game's assets, browse units, stories and items in a local viewer, replay story scenes with their art and voices, and export everything into organised folders.

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![Platforms](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-informational)

</div>

```mermaid
flowchart LR
    CDN[(Game asset CDN)] -->|refresh| Data[data/<br/>catalogs, tables, scripts]
    CDN -->|download / on demand| Raw[output/raw<br/>mirrored bundles and voices]
    Data --> Viewer[serve<br/>local web viewer]
    Raw --> Viewer
    Data --> Extract[extract<br/>organised files]
    Raw --> Extract
```

## Features

- **Asset catalog**: reads the game's Addressables catalogs and lists every bundle and asset, with categories and R18 grouping.
- **Mirror downloader**: fetches bundles and voice files in parallel, resumes interrupted runs and skips files it already has.
- **Game data export**: converts the master tables to readable JSON with named columns, and extracts every story script.
- **Local viewer** (`serve`):
  - Units with art, profile, stats, skills, voice lines and scenes.
  - Arena cards with art, scenes and sale periods.
  - The story library: main story, events with their run periods, raids, map events and more.
  - Runes with set effects, items, and a search across every asset in the catalog.
- **Scene player**: replays any story or character scene line by line, with the background, CG, characters, music, sound effects, voice and animated Spine scenes in sync.
- **Extraction** (`extract`): writes art, voices, transcripts, CGs, backgrounds, music, Spine scenes, item and rune sheets and the raw data into plain folders that are easy to browse or back up.
- **R18 control**: the viewer has an R18 toggle, and every download and extract command takes `--r18 Include|Exclude|Only`.

## Requirements

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or newer.
- The addresses of the game's WebGL build and its asset CDN.
- About 14 GiB of disk space for a full mirror. Partial mirrors are fine: the viewer and `extract` fetch what they need.

## Getting started

1. Build the tool:

   ```sh
   dotnet build RpgxArchive.slnx -c Release
   ```

   The CLI is `src/RpgxArchive.Cli/bin/Release/net8.0/rpgx-archive` (`rpgx-archive.exe` on Windows). The examples below call it `rpgx-archive`; `dotnet run --project src/RpgxArchive.Cli -- <command>` works too.

2. Copy `rpgx-archive.example.json` to `rpgx-archive.local.json` and fill in the server addresses:

   ```json
   {
     "gameRoot": "https://<game-host>/<path-to-webgl-build>/",
     "cdnRoot": "https://<cdn-host>/asset_bundles/",
     "serverType": "LIVE",
     "dataDir": "data",
     "outputDir": "output"
   }
   ```

   This file stays on your machine. `dataDir` and `outputDir` are optional and can point anywhere, for example an external drive (`"G:/RPGX/output"`). You can also pass `--game-root`, `--cdn-root`, `--server-type`, `--data` and `--output` to any command; command-line values take priority.

3. Fetch the catalogs, game data and story scripts:

   ```sh
   rpgx-archive refresh
   ```

   Run it again after a game update; unchanged catalogs are skipped.

4. Open the viewer:

   ```sh
   rpgx-archive serve
   ```

   Then go to `http://localhost:5190/`. Files you open are downloaded and cached the first time.

## Commands

| Command | What it does |
|---|---|
| `refresh` | Updates the asset catalogs, client metadata, game data tables, story scripts and voice index. |
| `list` | Prints asset paths or bundles from the catalog, or counts per folder with `--stats`. |
| `download` | Mirrors bundles (and voice files) into `output/raw`. |
| `tables` | Re-exports the game data tables to JSON. |
| `serve` | Starts the local viewer. |
| `extract` | Writes organised files into `output/extract`. |

Every command accepts `--data <dir>`, `--output <dir>` and `--config <file>`. Without `--data` and `--output`, the `dataDir` and `outputDir` from the config file are used, and otherwise `data` and `output`. Run any command with `--help` for its full options.

### Downloading

```sh
# Everything
rpgx-archive download

# Only story assets and voices, without R18 bundles
rpgx-archive download --categories adv,voice --r18 Exclude

# Bundles whose path contains every term, as a dry run
rpgx-archive download chr_0690 --dry-run
```

Categories: `adv`, `image`, `spine`, `live2d`, `audio`, `voice`, `effect`, `skill`, `battle`, `background`, `ui`, `system`, `other`.

### Viewer

```sh
rpgx-archive serve --port 5190
rpgx-archive serve --offline   # only use files already mirrored
rpgx-archive serve --lan       # reachable from other devices on your network
```

With `--lan`, the viewer prints the addresses to open from a phone or another computer on the same network. On Windows, allow the port through the firewall the first time it asks, or add an inbound rule for it.

The units page has a filter panel for rarity, element, trait, availability (standard, limited, event), theme (seasonal outfits and collaborations), release year and extras such as Live2D skins and animated scenes. Each unit page also lists the character's other versions.

Scene player controls:

| Key | Action |
|---|---|
| <kbd>→</kbd> / <kbd>Space</kbd> / click | Next line |
| <kbd>←</kbd> | Previous line |
| <kbd>A</kbd> | Auto-advance, waiting for each voice line |
| <kbd>R</kbd> | Replay the voice |
| <kbd>H</kbd> | Hide or show the text box (click the stage to show it again) |
| <kbd>F</kbd> | Fullscreen |

### Extracting

```sh
# Everything
rpgx-archive extract all

# One unit, including the voices of its scenes
rpgx-archive extract units --match uni00319 --voices

# Story transcripts and CGs without R18 content, using only mirrored files
rpgx-archive extract stories cg --r18 Exclude --offline

# Music and sound effects into another folder
rpgx-archive extract music sounds --to D:/archive
```

| Option | Description |
|---|---|
| `<sections>` | `units`, `cards`, `stories`, `cg`, `backgrounds`, `music`, `sounds`, `spine`, `items`, `runes`, `data`, or `all` |
| `--match <terms>` | Only entries whose id, name, title or script contains every term |
| `--r18 <mode>` | `Include` (default), `Exclude` or `Only` |
| `--voices` | Also copy the voice files used by story episodes and unit or card scenes |
| `--offline` | Use only bundles already in the mirror |
| `--to <dir>` | Destination folder (default `output/extract`) |
| `--concurrency <n>` | Entries processed in parallel (default 6) |

Files that already exist are skipped, so you can re-run an extraction after a game update and only new content is written.

<details>
<summary>Extract folder layout</summary>

```text
extract/
├── units/<id> <name>/
│   ├── info.json          full unit data
│   ├── profile.txt        profile, stats and skills
│   ├── art/<size>/*.png   XL, L, LDiff, M, S, battle and gacha art
│   ├── voices/*.ogg       voice lines, with voices.txt (file, label, text)
│   └── scenes/            scene transcripts, stills and (with --voices) voices
├── cards/<id> <name>/     arena card art, info and scenes
├── stories/<type>/<date> <key> <title>/<nn> <script> <title>.txt
├── cg/<script>/*.png      every story CG, grouped by the script that first shows it
├── backgrounds/*.png
├── music/*.m4a
├── sounds/*.m4a
├── spine/<scene>/         .atlas, .skel and texture pages for Spine viewers
├── items/                 items.csv and icons/
├── runes/                 runes.csv and images/
└── data/                  game data tables (JSON) and story scripts
```

Transcripts list each line as `【speaker】text  <voice id>`, with background, CG, music and sound changes noted in brackets.

</details>

## Data locations

Paths are relative to `dataDir` and `outputDir`.

| Folder | Contents |
|---|---|
| `data/catalogs` | Downloaded catalog files |
| `data/client` | Client metadata and the table schema |
| `data/tables` | Game data tables as JSON |
| `data/scripts` | Story scripts and CG variant lists |
| `output/raw` | Mirrored bundles and voice files |
| `output/cache` | Decoded images and audio used by the viewer |
| `output/extract` | Output of `extract` |

> [!NOTE]
> This tool is meant for personal archival of content you have access to. The downloaded assets belong to the game's rights holders; keep your mirror and extractions private.

## Project structure

| Project | Role |
|---|---|
| `src/RpgxArchive.Core` | Catalogs, downloads, Unity bundle reading, tables, story scripts and voices |
| `src/RpgxArchive.Web` | Viewer server, scene assets and extraction |
| `src/RpgxArchive.Cli` | The `rpgx-archive` command-line tool |

The viewer's Spine playback uses the Spine Runtimes 3.6 WebGL build, which is covered by the Spine Runtimes License.
