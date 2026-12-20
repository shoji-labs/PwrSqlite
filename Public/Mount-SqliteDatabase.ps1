function Mount-SqliteDatabase {
    <#
    .SYNOPSIS
        Mount a SQLite database file as a PwrSqlite PSDrive.
    .DESCRIPTION
        Convenience wrapper over New-PSDrive -PSProvider PwrSqlite. After mounting,
        browse with Get-ChildItem <Name>:\Tables, etc.
    .PARAMETER Path
        Path of an existing .db file.
    .PARAMETER Name
        Drive name to create. Defaults to the file's base name.
    .PARAMETER Scope
        PSDrive scope (Global, Local, Script). Defaults to Global so the drive
        outlives the calling function.
    .EXAMPLE
        Mount-SqliteDatabase ./library.db -Name lib
        Get-ChildItem lib:\Tables

    .LINK
        https://shoji-labs.github.io/docs/pwrsqlite/mount-sqlitedatabase
    #>
    [CmdletBinding(HelpUri = 'https://shoji-labs.github.io/docs/pwrsqlite/mount-sqlitedatabase')]
    [OutputType([System.Management.Automation.PSDriveInfo])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path,

        [Parameter(Position = 1)]
        [string]$Name,

        [ValidateSet('Global', 'Local', 'Script')]
        [string]$Scope = 'Global'
    )

    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)

    if (-not (Test-Path -LiteralPath $resolved)) {
        Write-Error "SQLite database not found at '$resolved'. Create it with New-SqliteDatabase."
        return
    }

    if (-not $Name) {
        $Name = [System.IO.Path]::GetFileNameWithoutExtension($resolved)
    }

    New-PSDrive -Name $Name -PSProvider PwrSqlite -Root $resolved -Scope $Scope
}
