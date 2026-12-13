# SplitSecondSearch

**Current version:** 1.0.7

SplitSecondSearch is a Windows desktop program for finding files and folders from a local index. You type, and the list filters as you type. The search covers only the folders you add. Opening the program loads the saved index and does not scan the disks.

The portable build is one exe, `release\SplitSecondSearch.exe`. Copy that file and run it. It does not need an installer, a .NET install, or a network connection.

## Index

Nothing is scanned at startup. The window searches the database already on disk.

Add the folders you want under **Tools → Options → Indexes**, one path per line, or with **Add folder**. A drive is just a folder:

```
C:\
D:\
```

Click **OK**. That scan is the first index. Later launches load `SplitSecondSearch.db` and watch those folders for new, renamed, and deleted files. **Tools → Rebuild index** (F5) scans them again. **Force rebuild** on the Indexes page does the same thing the next time you click **OK**.

A folder that is a whole NTFS volume, such as `C:\`, is read from the USN change journal when Windows allows the volume to be opened. Other folders are walked directory by directory. The program does not create or delete a journal unless you use **Create journal** or **Delete journal** on the Indexes page. It does not install a Windows service.

**File lists** are text files of paths, one per line. Those paths are added as themselves and are not scanned recursively. **Exclude** drops a path segment when the rule is a name, or a folder and everything under it when the rule contains a backslash. `System Volume Information` and `$Recycle.Bin` are excluded by default.

## Search

A space means AND. `|` means OR. `!` excludes the next term. Quotes search for a phrase. `*` and `?` are wildcards. Parentheses group terms, and OR binds looser than AND, so `foo bar | baz` is `(foo AND bar) OR baz`.

| Query | Matches |
|---|---|
| `ext:pdf` or `ext:jpg;png` | Those extensions |
| `size:>10mb`, `size:1kb..2mb`, `size:empty` | Size |
| `dm:today`, `dm:thisweek`, `dc:>=2024-01-01` | Modified, created, or accessed |
| `attrib:h`, `attrib:!s` | Attributes |
| `file:`, `folder:` | Files or folders, with an optional name |
| `path:windows`, `nopath:readme`, `parent:docs` | Full path, name only, or parent folder |
| `startwith:rep`, `endwith:.txt`, `len:>20` | Name edges and length |
| `runcount:>2` | Times the file has been opened from this program |
| `regex:^rep` | A regular expression on the name |

The toolbar switches are **Case**, **Word**, **Path**, and **Regex**. Fast ASCII search is on by default, so an ASCII query does not fold accents. Turn it off, and leave **Match diacritics** off, to treat `café` and `cafe` as the same name. A backslash searches the full path: `C:\DOWNLOAD\` finds what is inside that folder, and `C:` finds that drive. Quotes keep the backslashes.

The box beside the search field limits the list to Everything, Files, Folders, Audio, Video, Documents, Images, Archives, Executables, or files modified today.

**Help → Search syntax** shows the same notes inside the program.

## Window

Enter opens the selected item. Ctrl+Enter opens its folder. Ctrl+C copies the full path. Ctrl+Shift+C copies the folder. F2 renames. Delete moves the selection to the Recycle Bin. Alt+Enter opens properties. Drag a row to another program. **File → Export results** writes the current list as CSV.

Columns are Name, Path, Size, Extension, Type, Date modified, Date created, Date accessed, Attributes, and Run count. Click a heading to sort. Results larger than 100,000 stay unsorted until you click a heading.

Bookmarks keep a query and its match switches. Search history is under Ctrl+Down. The run count increases when you open a file from the list.

The default hotkey is Ctrl+Shift+F. **Run in the background** and **Show the tray icon** are off by default, so closing the window quits. Turn both on and closing the window leaves the program in the tray. **File → Exit**, or Exit on the tray menu, quits.

**Tools → Options → HTTP** can turn on a search page at `http://127.0.0.1:8080/`. It listens only on this computer, shows at most 500 rows, and does not download files. It is off by default.

## Command line

| Argument | Effect |
|---|---|
| `-search notes` | Show the window with that query |
| `-index-root C:\some\folder` | Index this folder for this run. Repeat the flag for more than one folder. |
| `-instance name` | Keep this copy separate from the default instance |
| `-startup` | Start hidden when **Run in the background** is on |
| `-quit` or `-exit` | Ask the running instance to exit |

A second launch with the same instance name focuses the window that is already open.

## Requirements

| Use | What you need |
|---|---|
| Build from source | Windows, and the .NET 10 SDK |
| Run `release\SplitSecondSearch.exe` | 64-bit Windows. The .NET runtime is inside the exe. |

## Portable copy

Run:

`release\SplitSecondSearch.exe`

That file is the whole program. Settings and the index are created in a `Database` folder next to the exe, not inside the temporary folder the runtime unpacks. Copy the exe to move the program. Copy the `Database` folder with it if you want to keep the index.

Build it from source with:

```bat
dotnet publish src\SplitSecondSearch.App\SplitSecondSearch.App.csproj -p:PublishProfile=Portable
```

## Run from source

```bat
dotnet build SplitSecondSearch.slnx -c Release
```

The program is:

`src\SplitSecondSearch.App\bin\Release\net10.0-windows\SplitSecondSearch.exe`

That copy uses the .NET 10 desktop runtime installed on the machine. `release\SplitSecondSearch.exe` does not.

## Files written on this PC

Settings always stay next to the exe, so a custom database folder can be found again. The database file follows the Indexes setting.

| File | Purpose |
|---|---|
| `Database\settings.json` | Window, search, folders to index, and the database folder. This path stays next to the exe. |
| `Database\run-counts.json` | How often each file was opened from the program. |
| `Database\SplitSecondSearch.db` | The index, when the database location is left at the default. |
| `<folder you chose>\SplitSecondSearch.db` | The index, when **Save database to** points somewhere else. |

**Compress database** is on by default. The `Database` folder and the folder that holds the database are excluded from the index.

**Start with Windows** writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SplitSecondSearch`. Turning it off removes that value. Nothing else is written to the registry, and the program does not contact the network unless you turn on the local HTTP page.

## Project layout

| Path | Role |
|---|---|
| `SplitSecondSearch.slnx` | Solution |
| `src\SplitSecondSearch.App` | WPF window, options, tray, indexing service |
| `src\SplitSecondSearch.Core` | Catalog, USN journal, search language, database file |
| `src\SplitSecondSearch.Tests` | Console checks for search, the catalog file, and folder indexing |
| `src\ICON\SplitSecondSearch.ico` | Icon embedded in the exe, the window, and the tray |
| `src\SplitSecondSearch.App\Properties\PublishProfiles\Portable.pubxml` | Single-file publish into `release\` |
| `release\SplitSecondSearch.exe` | Self-contained 64-bit program |
| `CHANGELOG.md` | What this version contains |

## Version history

See [CHANGELOG.md](CHANGELOG.md).
