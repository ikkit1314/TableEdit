param([int]$AppProcessId, [string]$Staged, [string]$Installed, [switch]$NoDialog)
$ErrorActionPreference = 'Stop'
$backup = "$Installed.previous-$([Guid]::NewGuid().ToString('N'))"
$log = Join-Path $PSScriptRoot 'install.log'
try {
    if (!(Test-Path -LiteralPath (Join-Path $Staged 'TableEdit.exe'))) { throw 'Staged application missing' }
    $process = Get-Process -Id $AppProcessId -ErrorAction SilentlyContinue
    if ($process -and !$process.WaitForExit(60000)) { throw 'TableEdit did not exit; installation cancelled' }
    # Other instances must also close before the portable folder can be replaced.
    foreach ($other in @(Get-Process -Name TableEdit -ErrorAction SilentlyContinue)) {
        if ($other.Path -eq (Join-Path $Installed 'TableEdit.exe')) { throw 'Another TableEdit instance is still running. Close it and retry.' }
    }
    Move-Item -LiteralPath $Installed -Destination $backup
    try {
        Move-Item -LiteralPath $Staged -Destination $Installed
        Start-Process -FilePath (Join-Path $Installed 'TableEdit.exe') -WorkingDirectory $Installed
    } catch {
        if (Test-Path -LiteralPath $Installed) { Move-Item -LiteralPath $Installed -Destination $Staged }
        Move-Item -LiteralPath $backup -Destination $Installed
        throw
    }
    # Keep the previous folder for recovery; it may contain user documents.
    "Update installed. Previous folder: $backup" | Set-Content -LiteralPath $log
} catch {
    $_ | Out-String | Set-Content -LiteralPath $log
    if ($NoDialog) { throw }
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show("The update could not be installed. Your previous files were retained. Details: $log", 'TableEdit update')
}
