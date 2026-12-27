<p align="center"><img src="docs/icon.png" width="96" alt=""></p>
<h1 align="center">DiskDeck</h1>
<p align="center"><b>See what fills your drives.</b></p>
<p align="center">
  <a href="https://github.com/athathin/DiskDeck/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/athathin/DiskDeck?label=release&color=7C5CFF"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-2B2F3A">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/github/license/athathin/DiskDeck?color=2B2F3A"></a>
</p>
<p align="center">
  <a href="https://github.com/athathin/DiskDeck/releases/latest/download/DiskDeck-win-x64.exe"><b>Download DiskDeck</b></a> ·
  <a href="https://github.com/athathin/DiskDeck/releases">All releases</a> ·
  <a href="#build-from-source">Build from source</a> ·
  <a href="https://github.com/athathin/AppDeck#the-deck-apps">The Deck apps</a>
</p>

![DiskDeck](docs/screenshots/main.png)

DiskDeck shows a drive or folder as a map of blocks, each one as big as the space it takes, so the files and folders filling your disk stand out at a glance. It reads a whole drive in seconds, follows changes live while it's open, and helps you free space: file types, the biggest files, snapshots to compare over time, clean-up of caches and leftovers, and duplicate files.

## Show, Don't Tell

| Feature | Preview |
| :-- | :-- |
| **The map**<br>Zoom in with the wheel or a double-click, back with the mouse's back button; free space shown on drives. | <a href="docs/screenshots/main.png"><img src="docs/screenshots/main.png" width="460" alt="The map"></a> |
| **File types**<br>How much each kind of file and each extension takes, colored like the map. | <a href="docs/screenshots/types.png"><img src="docs/screenshots/types.png" width="460" alt="File types"></a> |
| **Biggest files**<br>The 100 biggest files or folders, by size, name or age, with export. | <a href="docs/screenshots/biggest.png"><img src="docs/screenshots/biggest.png" width="460" alt="Biggest files"></a> |
| **Clean up**<br>Caches, temp files, the Recycle Bin, Windows.old and node_modules, each with its size. | <a href="docs/screenshots/cleanup.png"><img src="docs/screenshots/cleanup.png" width="460" alt="Clean up"></a> |
| **Duplicates**<br>Files with exactly the same contents, compared byte for byte. | <a href="docs/screenshots/duplicates.png"><img src="docs/screenshots/duplicates.png" width="460" alt="Duplicates"></a> |

## Everything it does

- **Map of blocks** for any drive or folder: zoom in and out with the wheel, double-click, back and forward, up one level.
- **Fast scan**: run as administrator on an NTFS drive, it reads the drive's file table directly (a whole drive in seconds); otherwise it lists folders on several threads.
- **Live changes**: the map follows files being added, changed and removed while it's open.
- **Filter and search**: by name, `*.ext` patterns, minimum size and age; the map shows only what matches.
- **File types** by kind and extension, and the **100 biggest** files or folders.
- **Snapshots**: save a scan (or let DiskDeck save one by itself) and compare later to see what grew and what's gone.
- **Clean up** known caches, temp files, the Recycle Bin, Windows.old and node_modules.
- **Duplicates**: same size, then the same bytes.
- **Tabs** for several drives or folders at once (Ctrl+T, Ctrl+W, Ctrl+Tab), moved by dragging.
- **Delete** to the Recycle Bin, with a "Delete permanently?" warning when the bin can't take it.
- **Export** lists to CSV or text, **size on disk**, and a **right-click menu** entry in Explorer ("Open in DiskDeck").

## Downloads

- [**DiskDeck-win-x64.exe**](https://github.com/athathin/DiskDeck/releases/latest/download/DiskDeck-win-x64.exe): the latest version for 64-bit Windows 10 and 11.
  One file, nothing to install first (.NET is built in). Put it in a folder of its own and start it.
- [All releases and their notes](https://github.com/athathin/DiskDeck/releases).
- Windows may say it "protected your PC" the first time, because the file isn't signed: choose **More info › Run anyway**.

## Updates

DiskDeck keeps itself up to date from this page's releases (**Settings › System**, on by default): when it starts, it installs the latest release. A new version that fails to start is swapped back for the one before. After an update the **release notes** show what changed, once (*Don't show again* turns that off; Settings shows them any time). [Report a bug, request a feature, or share a thought](https://github.com/athathin/DiskDeck/issues/new/choose).

## Build from source

With the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/athathin/DiskDeck
cd DiskDeck
dotnet publish DiskDeck/DiskDeck.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out
```

Releases are built and signed on the developer's PC. The app only installs an update with that signature (`<file>.sig`, checked in `Signing.cs`), whoever put it on GitHub.

## The Deck apps

DiskDeck is one of the Deck apps: small Windows (and Android) apps that work offline, in the same look. [AppDeck](https://github.com/athathin/AppDeck) installs and updates all of them.

| | App | What it's for |
| :-: | :-- | :-- |
| <img src="https://raw.githubusercontent.com/athathin/AppDeck/main/docs/icon.png" width="32" alt=""> | [AppDeck](https://github.com/athathin/AppDeck) | One place for all the Deck apps: open, install, update and remove them, PC and phone. |
| <img src="https://raw.githubusercontent.com/athathin/BarDeck/main/docs/icon.png" width="32" alt=""> | [BarDeck](https://github.com/athathin/BarDeck) | A floating bar in place of the Windows 11 taskbar, with its own Start, search, Alt+Tab and quick settings. |
| <img src="https://raw.githubusercontent.com/athathin/ChatDeck/main/docs/icon.png" width="32" alt=""> | [ChatDeck](https://github.com/athathin/ChatDeck) | Offline AI chat on your own PC (Ollama), with a Code mode and a memory. |
| <img src="https://raw.githubusercontent.com/athathin/CleanDeck/main/docs/icon.png" width="32" alt=""> | [CleanDeck](https://github.com/athathin/CleanDeck) | Uninstaller that also removes the leftovers, with a backup of everything it removes. |
| <img src="https://raw.githubusercontent.com/athathin/DiskDeck/main/docs/icon.png" width="32" alt=""> | **DiskDeck** | Shows what fills your drives as a map of blocks, with clean-up and duplicates. |
| <img src="https://raw.githubusercontent.com/athathin/FileDeck/main/docs/icon.png" width="32" alt=""> | [FileDeck](https://github.com/athathin/FileDeck) | File manager with tabs, two folders side by side, instant search, previews and fast copying. |
| <img src="https://raw.githubusercontent.com/athathin/GameDeck/main/GameDeck/Assets/icon.png" width="32" alt=""> | [GameDeck](https://github.com/athathin/GameDeck) · [for Android](https://github.com/athathin/GameDeck-Android) | Every PC game launcher in one library, with a controller-driven Big Picture mode. |
| <img src="https://raw.githubusercontent.com/athathin/MusicDeck/main/docs/icon.png" width="32" alt=""> | [MusicDeck](https://github.com/athathin/MusicDeck) · [for Android](https://github.com/athathin/MusicDeck-Android) | Music player for your own files, plus streaming from YouTube, SoundCloud and Bandcamp. |
| <img src="https://raw.githubusercontent.com/athathin/NetDeck/main/docs/icon.png" width="32" alt=""> | [NetDeck](https://github.com/athathin/NetDeck) | The devices on your network, watched from the tray, with alerts, health and tools. |
| <img src="https://raw.githubusercontent.com/athathin/PackDeck/main/docs/icon.png" width="32" alt=""> | [PackDeck](https://github.com/athathin/PackDeck) | Archive tool on 7-Zip: open, extract and create .zip, .7z, .rar and more from the right-click menu. |
| <img src="https://raw.githubusercontent.com/athathin/PlanDeck/main/docs/icon.png" width="32" alt=""> | [PlanDeck](https://github.com/athathin/PlanDeck) · [for Android](https://github.com/athathin/PlanDeck-Android) | Notes, tasks, calendar and reminders, with desktop sticky notes and a phone app. |
| <img src="https://raw.githubusercontent.com/athathin/SenseDeck/main/docs/icon.png" width="32" alt=""> | [SenseDeck](https://github.com/athathin/SenseDeck) | Hardware monitor: temperatures, loads, fans, battery and drive health, with history and alerts. |
| <img src="https://raw.githubusercontent.com/athathin/SpecDeck/main/docs/icon.png" width="32" alt=""> | [SpecDeck](https://github.com/athathin/SpecDeck) | Everything that's in your PC, part by part, with upgrade advice and reports that are safe to share. |
| <img src="https://raw.githubusercontent.com/athathin/SyncDeck/main/docs/icon.png" width="32" alt=""> | [SyncDeck](https://github.com/athathin/SyncDeck) · [for Android](https://github.com/athathin/SyncDeck-Android) | Keeps folders in step between your PC and phone over Wi-Fi, plus phone notifications and calls on the PC. |
| <img src="https://raw.githubusercontent.com/athathin/TapDeck/main/docs/icon.png" width="32" alt=""> | [TapDeck](https://github.com/athathin/TapDeck) · [for Android](https://github.com/athathin/TapDeck-Android) | Turns your phone into a button panel for your PC: programs, games, keys and more, one tap each. |
| <img src="https://raw.githubusercontent.com/athathin/TidyDeck/main/docs/icon.png" width="32" alt=""> | [TidyDeck](https://github.com/athathin/TidyDeck) | Boxes on your desktop that keep its files and shortcuts in order. |

## License

[MIT](LICENSE). Copyright (c) 2026 athathin.
