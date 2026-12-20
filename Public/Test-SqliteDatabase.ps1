function Test-SqliteDatabase {
    <#
    .SYNOPSIS
        Test whether a file is a SQLite database.
    .DESCRIPTION
        Checks the file's first 16 bytes against the SQLite magic header rather
        than opening a connection, so it is fast and does not need the native
        engine. Returns $true/$false per file. Accepts pipeline input, including
        FileInfo objects from Get-ChildItem.
    .PARAMETER Path
        One or more file paths to test. Relative paths resolve against the current
        location. Missing or unreadable files return $false.
    .EXAMPLE
        Test-SqliteDatabase ./library.db
    .EXAMPLE
        Get-ChildItem *.db | Test-SqliteDatabase
    .EXAMPLE
        # List only the real SQLite files in a folder.
        Get-ChildItem | Where-Object { $_ | Test-SqliteDatabase }

    .LINK
        https://shoji-labs.github.io/docs/pwrsqlite/test-sqlitedatabase
    #>
    [CmdletBinding(HelpUri = 'https://shoji-labs.github.io/docs/pwrsqlite/test-sqlitedatabase')]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'PSPath')]
        [string[]]$Path
    )

    begin {
        # Every valid SQLite database begins with these 16 bytes: the UTF-8 string
        # "SQLite format 3" plus a nul terminator. See https://www.sqlite.org/fileformat.html
        $header = [byte[]]@(0x53,0x51,0x4C,0x69,0x74,0x65,0x20,0x66,0x6F,0x72,0x6D,0x61,0x74,0x20,0x33,0x00)
    }

    process {
        foreach ($item in $Path) {
            $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($item)

            if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
                Write-Verbose "Not a file: $resolved"
                $false
                continue
            }

            $stream = $null
            try {
                $stream = [System.IO.File]::OpenRead($resolved)
                $buffer = [byte[]]::new($header.Length)
                $read = $stream.Read($buffer, 0, $buffer.Length)

                $isSqlite = $read -eq $header.Length
                for ($i = 0; $isSqlite -and $i -lt $header.Length; $i++) {
                    if ($buffer[$i] -ne $header[$i]) { $isSqlite = $false }
                }
                $isSqlite
            } catch {
                Write-Verbose "Cannot read '${resolved}': $($_.Exception.Message)"
                $false
            } finally {
                if ($stream) { $stream.Dispose() }
            }
        }
    }
}
