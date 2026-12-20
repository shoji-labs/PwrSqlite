# PwrSqlite

A cross-platform PowerShell **provider** that exposes a SQLite database file as a
navigable PSDrive. Browse tables, views and indexes with `Get-ChildItem`; read and
mutate rows with `Get-Item` / `New-Item` / `Set-Item` / `Remove-Item`.

**Documentation:** [shoji-labs.github.io/docs/pwrsqlite](https://shoji-labs.github.io/docs/pwrsqlite/). `Get-Help <command> -Online` opens a command's page.

SQLite is the embedded local database used by Plex, Jellyfin, Emby and Kodi's
default library - a single file, no server. PwrSqlite is backed by
[`Microsoft.Data.Sqlite`](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
with the bundled native engine, so it needs **no system SQLite install** and has
**no Windows-only dependency**: it runs on Windows, Linux and macOS (x64/arm64).

## Quick start

```powershell
Import-Module ./PwrSqlite.psd1

# Create a database, optionally seeding it with SQL.
New-SqliteDatabase ./library.db -InitialSql 'CREATE TABLE Movies (id INTEGER PRIMARY KEY, title TEXT, year INT);'

# Mount it as a drive.
Mount-SqliteDatabase ./library.db -Name lib

# Browse.
Get-ChildItem lib:\                  # Tables, Views, Indexes
Get-ChildItem lib:\Tables            # tables with Type + RowCount
Get-ChildItem lib:\Tables\Movies     # rows as objects

# Mutate.
New-Item lib:\Tables\Movies -ItemType Row -Value @{ title = 'Dune'; year = 2021 }
Set-Item lib:\Tables\Movies\1 -Value @{ year = 2024 }
Remove-Item lib:\Tables\Movies\1

Remove-PSDrive lib
```

## Drive layout

```
lib:\
  Tables\<table>\<rowid>   rows as PSObjects (read + write)
  Views\<view>             view definitions (read, drop)
  Indexes\<index>          index definitions (read, drop)
```

## Commands

| Command | Purpose |
|---|---|
| `New-SqliteDatabase -Path <file> [-InitialSql <sql>] [-Force]` | Create a new `.db` file. |
| `Mount-SqliteDatabase -Path <file> [-Name <drive>] [-Scope <scope>]` | Mount an existing file as a PwrSqlite drive. |
| `Test-SqliteDatabase -Path <file>` | Fast `$true`/`$false` check of the SQLite magic header; pipeline-friendly. |

Schema and row edits go through the standard provider cmdlets (`New-Item`,
`Set-Item`, `Remove-Item`, `Get-Item`, `Get-ChildItem`). Values are passed as
parameters and identifiers are quoted, so inserts/updates are injection-safe.

## Building

`lib/` is produced from `src/` on first import (the manifest's `ScriptsToProcess`
runs `build.ps1`, which `dotnet publish`es the provider plus its dependencies and
the per-platform native engines). A .NET SDK is required for that first build.
Rebuild explicitly with:

```powershell
./build.ps1 -Force
```
