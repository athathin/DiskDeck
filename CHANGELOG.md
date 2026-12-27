# Changelog

What changed in each version of DiskDeck. The newest version is always on the [releases page](https://github.com/athathin/DiskDeck/releases/latest), and DiskDeck installs it by itself (Settings › System).

## 0.1.6 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes DiskDeck start empty, and a damaged one is kept as a copy.

## 0.1.5 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on DiskDeck's GitHub page is never
  installed; Settings › System then says so.
- As administrator, DiskDeck keeps the files it unpacks in a folder that other programs can't change.

New:
- "Restart as administrator" is on the Drives page too, and the switch for starting DiskDeck as administrator is now in Settings › System.

## 0.1.4 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put DiskDeck on the desktop and in the Start menu, or take it away again.

## 0.1.3 (22 Dec 2026)

Changed:
- A finished scan that stays open rests until something on the drive changes, instead of looking every second.

## 0.1.2 (22 Dec 2026)

Fixed:
- A file or folder with a damaged date (past the year 9999) no longer breaks a scan: it is shown and counted like the others.

## 0.1.1 (22 Dec 2026)

Fixed:
- An update whose download stalls no longer keeps DiskDeck from opening: after 30 seconds without any data it gives up, DiskDeck starts
  as it is, and the update is tried again later.

## 0.1.0 (20 Dec 2026)

New:
- A map of blocks for any drive or folder, each block as big as the space it takes; zoom with the wheel or a double-click, back with the mouse's back button.
- Fast scan as administrator on NTFS drives (reads the drive's file table directly), with a normal scan as the fallback.
- Live changes while DiskDeck is open.
- Filter and search by name, `*.ext` patterns, size and age.
- File types by kind and extension, and the 100 biggest files or folders.
- Snapshots, saved by hand or by themselves, and a compare that shows what grew and what's gone.
- Clean up of caches, temp files, the Recycle Bin, Windows.old and node_modules.
- Duplicate files.
- Tabs for several drives or folders at once.
- Delete to the Recycle Bin, with a "Delete permanently?" warning when the bin can't take it.
- Free space on drives, size on disk, export to CSV or text, and "Open in DiskDeck" in Explorer's right-click menu.
- Updates by itself from GitHub releases (Settings › System).
