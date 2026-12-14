#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release',
    [switch]$Force,
    [string]$DotnetVersion = '10'
)

# The body runs in a child scope on purpose.
#
# The manifest runs this file through ScriptsToProcess, which executes in the
# CALLER'S session state - the global scope of whoever imported PwrSqlite. A
# bare `$ErrorActionPreference = 'Stop'` there is not a setting for this build,
# it is a setting for that entire session, and it stays after the import
# returns. Inside `& { }` the assignment is local and disappears with the scope.
& {
    $ErrorActionPreference = 'Stop'

    $root = $PSScriptRoot
    $proj = Join-Path $root 'src' 'PwrSqlite.csproj'
    $lib = Join-Path $root 'lib'
    $target = Join-Path $lib 'PwrSqlite.dll'

    if (-not $Force -and (Test-Path $target)) {
        Write-Verbose "PwrSqlite.dll already present at $target; skipping build. Pass -Force to rebuild."
        return
    }

    $sdks = dotnet --list-sdks 2>&1
    if (-not $sdks -or ($sdks -is [System.Management.Automation.ErrorRecord])) {
        if (Get-Command apk -ErrorAction SilentlyContinue) {
            Write-Host "No .NET SDK found; installing dotnet${DotnetVersion}-sdk via apk..."
            & apk add --no-progress "dotnet${DotnetVersion}-sdk"
        } elseif (Get-Command apt-get -ErrorAction SilentlyContinue) {
            Write-Host "No .NET SDK found; installing dotnet-sdk-${DotnetVersion}.0 via apt-get..."
            & apt-get install -y "dotnet-sdk-${DotnetVersion}.0"
        }
    }

    Write-Host "Building PwrSqlite.dll..."

    # `dotnet publish` (not build) so the output carries Microsoft.Data.Sqlite,
    # its SQLitePCLRaw dependencies, the runtimes/<rid>/native engines for every
    # platform, and the .deps.json that PowerShell 7's per-module
    # AssemblyLoadContext reads to resolve all of them at import time.
    dotnet publish $proj -c $Configuration -o $lib | Write-Verbose
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    if (-not (Test-Path $target)) { throw "Build output not found: $target" }
    Write-Verbose "Published PwrSqlite to $lib."
}
