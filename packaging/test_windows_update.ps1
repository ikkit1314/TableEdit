$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP "TableEdit updater ' check"
$installed = Join-Path $root 'installed'
$staged = Join-Path $root 'staged'
New-Item -ItemType Directory -Force $installed, $staged | Out-Null
Copy-Item dist/windows-test/* $installed -Recurse
Copy-Item dist/windows-test/* $staged -Recurse
Set-Content (Join-Path $installed 'user.csv') 'preserved'
Set-Content (Join-Path $staged 'user.csv') 'preserved'
$env:TABLEEDIT_NO_UPDATE_CHECK = '1'
# The helper waits for an actual process to exit before swapping.
$waiter = Start-Process powershell -ArgumentList '-NoProfile -Command Start-Sleep -Seconds 2' -PassThru
& ./src/WindowsInstall.ps1 -AppProcessId $waiter.Id -Staged $staged -Installed $installed -NoDialog
Start-Sleep -Seconds 5
$app = @(Get-Process TableEdit -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $installed 'TableEdit.exe') })
if ($app.Count -ne 1) { throw 'Updated app did not relaunch' }
if ((Get-Content (Join-Path $installed 'user.csv')) -ne 'preserved') { throw 'User file lost' }
if (!(Get-ChildItem $root -Directory -Filter 'installed.previous-*')) { throw 'Recovery folder missing' }
$app | Stop-Process
Write-Output 'PASS: Windows installer waited, swapped, preserved data, retained backup, and relaunched'

Start-Sleep -Seconds 2
New-Item -ItemType Directory -Force $staged | Out-Null
Set-Content (Join-Path $staged 'TableEdit.exe') 'invalid executable'
$failed = $false
try { & ./src/WindowsInstall.ps1 -AppProcessId 2147483647 -Staged $staged -Installed $installed -NoDialog }
catch { $failed = $true }
if (!$failed) { throw 'Invalid executable unexpectedly launched' }
if (!(Test-Path (Join-Path $installed 'coreclr.dll'))) { throw 'Rollback did not restore old app' }
if ((Get-Content (Join-Path $installed 'user.csv')) -ne 'preserved') { throw 'Rollback lost user data' }
Write-Output 'PASS: failed relaunch rolls back to previous application'
