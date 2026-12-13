# Changelog

## [1.0.1] - 2026-12-09

### Fixed
- The results scrollbar continues through the whole list instead of stopping after the first few pages.
- Clicking a file name opens the file. The click no longer fails with "Run is not a Visual".
- Double-clicking a column edge only resizes that column. It no longer opens the selected file.

## [1.0.0] - 2026-12-09

### Added

- SplitSecondSearch 1.0.0, a .NET 10 desktop search program for 64-bit Windows.
- A local file and folder index. Opening the program loads `SplitSecondSearch.db` and does not scan the disks.
- Folders to index, added under **Tools → Options → Indexes**. `C:\` and `D:\` are indexed only when they are on that list.
- NTFS volumes on that list are read from the USN change journal when the volume can be opened. Other folders are walked. Creating or deleting a journal is a separate action on the Indexes page.
- File lists, exclude rules, and live updates for the folders that are indexed.
- Search as you type, with AND, OR, NOT, quotes, wildcards, parentheses, and the `ext`, `size`, `dm`, `dc`, `da`, `attrib`, `file`, `folder`, `path`, `nopath`, `parent`, `startwith`, `endwith`, `len`, `runcount`, and `regex` terms.
- Case, whole word, path, regex, diacritics, and fast ASCII switches, plus result presets.
- Columns, sort, bookmarks, search history, and run counts.
- Open, reveal, copy, rename, Recycle Bin, properties, drag and drop, and CSV export.
- Tray icon, Ctrl+Shift+F, one window per instance, and an optional Start with Windows entry.
- A database location on the Indexes page. The default file is `Database\SplitSecondSearch.db` next to the exe. **Save database to** stores it in another folder.
- A local search page on `127.0.0.1`, off by default. It does not download files.
- A self-contained `release` folder that runs without installing .NET.
- The application icon from `src\ICON\SplitSecondSearch.ico` on the exe, the window, and the tray.

[1.0.1]: https://github.com/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/compare/v1.0.0
