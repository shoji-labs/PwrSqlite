---
name: pwrsqlite-provider
description: "Read when creating, browsing or editing a SQLite database (.db/.sqlite file) from PowerShell - the kind of local embedded database Plex, Jellyfin and Kodi use - or when working on the PwrSqlite module itself. Covers New-SqliteDatabase and Mount-SqliteDatabase, the Tables/Views/Indexes drive hierarchy navigated with Get-ChildItem, row read/insert/update/delete via Get-Item/New-Item -ItemType Row/Set-Item/Remove-Item, that the provider is a compiled cross-platform NavigationCmdletProvider over Microsoft.Data.Sqlite with no system install, why lib/ is gitignored and built on first import, and the native-engine DllImportResolver and no-pooling file-lock gotchas."
---

# PwrSqlite - SQLite as a PowerShell drive

A cross-platform binary provider that exposes a single SQLite database **file** as
a navigable PSDrive. SQLite (not MySQL) is the embedded local database used by
Plex, Jellyfin, Emby and Kodi's default library. The engine is
`Microsoft.Data.Sqlite` with the `SQLitePCLRaw.bundle_e_sqlite3` native batteries,
so there is no system SQLite install and no Windows-only dependency - it runs on
Windows, Linux and macOS (x64/arm64).

## Create and mount

```powershell
# Create a new database file (optionally seed it with SQL).
New-SqliteDatabase ./library.db -InitialSql 'CREATE TABLE Movies (id INTEGER PRIMARY KEY, title TEXT, year INT);'

# Mount it as a drive (defaults the drive name to the file base name).
Mount-SqliteDatabase ./library.db -Name lib
# or the raw form:
New-PSDrive -Name lib -PSProvider PwrSqlite -Root (Resolve-Path ./library.db)
```

`New-PSDrive`/`Mount-SqliteDatabase` require the file to already exist; create it
first with `New-SqliteDatabase`.

`Test-SqliteDatabase <file>` returns `$true`/`$false` by checking the 16-byte
SQLite magic header (`"SQLite format 3\0"`) - fast, no connection, no native
engine needed. It takes pipeline input, so `Get-ChildItem *.db | Test-SqliteDatabase`
and `Get-ChildItem | Where-Object { $_ | Test-SqliteDatabase }` both work. Missing
or unreadable files return `$false`.

## Drive hierarchy

```
lib:\
  Tables\<table>\<rowid>   rows as objects (read + write)
  Views\<view>             view definitions (read, drop)
  Indexes\<index>          index definitions (read, drop)
```

```powershell
Get-ChildItem lib:\                 # Tables, Views, Indexes
Get-ChildItem lib:\Tables           # each table + Type + RowCount
Get-ChildItem lib:\Tables\Movies    # every row as a PSObject (RowId + columns)
Get-Item      lib:\Tables\Movies\2  # one row by rowid
cd lib:\Tables\Movies               # navigation works; Test-Path works
```

## Mutating

| Operation | Command |
|---|---|
| Create table | `New-Item lib:\Tables\Actors -ItemType Table -Value 'id INTEGER PRIMARY KEY, name TEXT'` |
| Insert row | `New-Item lib:\Tables\Movies -ItemType Row -Value @{ title='Dune'; year=2021 }` |
| Update row | `Set-Item lib:\Tables\Movies\3 -Value @{ year=2024 }` |
| Delete row | `Remove-Item lib:\Tables\Movies\1` |
| Drop table | `Remove-Item lib:\Tables\Actors` |
| Create view | `New-Item lib:\Views\Recent -ItemType View -Value 'SELECT * FROM Movies WHERE year>=2000'` |
| Create index | `New-Item lib:\Indexes\idx_year -ItemType Index -Value 'Movies(year)'` |

Rows are keyed by SQLite's `rowid`. `-Value` for a row is a hashtable (or any
object) of `column = value`; values are passed as parameters, identifiers are
quoted, so both are injection-safe. `-Value` for a table is the raw column DDL;
for a view the `SELECT`; for an index the `table(columns)` clause.

## Module internals and gotchas

- **Compiled provider.** A true `Get-ChildItem` provider must be a .NET
  `NavigationCmdletProvider` (`src/SqliteProvider.cs`); PowerShell classes cannot
  be providers. Targets `net8.0`, references `PowerShellStandard.Library`
  (compile-only) and `Microsoft.Data.Sqlite`.
- **`lib/` is gitignored and built on first import.** The manifest's
  `ScriptsToProcess = build.ps1` runs `dotnet publish` into `lib/` before
  `NestedModules` loads `lib/PwrSqlite.dll`. After a fresh clone the first import
  builds it (needs a .NET SDK); pass `-Force` to `build.ps1` to rebuild.
- **Native engine resolver.** PowerShell's per-module AssemblyLoadContext honours
  the module's `.deps.json` for managed deps but NOT its native search paths, so
  `[DllImport("e_sqlite3")]` would fail with `DllNotFoundException`.
  `src/SqliteNativeLoader.cs` registers a `[ModuleInitializer]`
  `NativeLibrary.SetDllImportResolver` that loads the right
  `runtimes/<rid>/native/` engine for the running OS/arch. Don't remove it.
- **Pooling is off.** The drive owns one long-lived `SqliteConnection`;
  `Pooling=false` so `Remove-PSDrive` actually releases the file handle (otherwise
  the `.db` stays locked on Windows and can't be moved or deleted).
- **Path model.** PowerShell prepends the drive `Root` (the file path) to every
  provider path; `ParsePath` strips that prefix before splitting on `\`/`/`.
