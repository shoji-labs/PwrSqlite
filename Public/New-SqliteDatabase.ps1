function New-SqliteDatabase {
    <#
    .SYNOPSIS
        Create a new SQLite database file.
    .DESCRIPTION
        Creates an empty SQLite database at the given path (optionally running an
        initial SQL script), then returns the created file. Use Mount-SqliteDatabase
        or New-PSDrive to browse it afterwards.
    .PARAMETER Path
        Path of the .db file to create. Relative paths resolve against the current
        location.
    .PARAMETER InitialSql
        Optional SQL to run once against the new database, e.g. CREATE TABLE statements.
    .PARAMETER Force
        Overwrite an existing file at Path.
    .EXAMPLE
        New-SqliteDatabase ./library.db -InitialSql 'CREATE TABLE Movies (id INTEGER PRIMARY KEY, title TEXT);'

    .LINK
        https://shoji-labs.github.io/docs/pwrsqlite/new-sqlitedatabase
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium', HelpUri = 'https://shoji-labs.github.io/docs/pwrsqlite/new-sqlitedatabase')]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path,

        [Parameter(Position = 1)]
        [string]$InitialSql,

        [switch]$Force
    )

    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)

    if ((Test-Path -LiteralPath $resolved) -and -not $Force) {
        Write-Error "A file already exists at '$resolved'. Pass -Force to overwrite it."
        return
    }

    if (-not $PSCmdlet.ShouldProcess($resolved, 'Create SQLite database')) { return }

    if ((Test-Path -LiteralPath $resolved) -and $Force) {
        Remove-Item -LiteralPath $resolved -Force
    }

    $created = [PwrSqlite.SqliteDatabase]::Create($resolved, $InitialSql)
    Get-Item -LiteralPath $created
}
