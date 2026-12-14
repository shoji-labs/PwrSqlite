# Load the public functions. The provider itself (SqliteProvider) is a binary
# provider registered automatically when NestedModules loads lib\PwrSqlite.dll.
$publicRoot = Join-Path $PSScriptRoot 'Public'
if (Test-Path $publicRoot) {
    Get-ChildItem -Path $publicRoot -Filter '*.ps1' | ForEach-Object {
        . $_.FullName
    }
}

Export-ModuleMember -Function 'New-SqliteDatabase', 'Mount-SqliteDatabase', 'Test-SqliteDatabase'
