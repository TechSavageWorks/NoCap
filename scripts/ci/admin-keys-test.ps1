# Runs admin-keys-test.cs against a built NoCap.exe, with the setting off (Windows withholds the key) and on.
# For a throwaway CI desktop only: it writes this account's NoCap settings and turns off Snipping Tool's PrtScn.
param([Parameter(Mandatory)] [string] $Exe)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
$work = Join-Path $env:RUNNER_TEMP 'admin-keys'
New-Item -ItemType Directory -Force $work, "$env:APPDATA\NoCap" | Out-Null
$test = Join-Path $work 'admin-keys-test.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe "/out:$test" /r:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'admin-keys-test.cs')
if ($LASTEXITCODE -ne 0) { throw 'admin-keys-test.cs did not compile' }
Set-ItemProperty 'HKCU:\Control Panel\Keyboard' PrintScreenKeyForSnippingEnabled 0 -Type DWord
Get-Process explorer, ScreenClippingHost, SnippingTool, NoCap -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 3
$app = 'C:\NoCapAdminKeysTest'; New-Item -ItemType Directory -Force $app | Out-Null; Copy-Item (Join-Path (Split-Path $Exe) '*') $app -Recurse -Force
$Exe = Join-Path $app 'NoCap.exe'
$user = 'nocaptest'; $pass = 'Nc!' + [Guid]::NewGuid().ToString('N')
New-LocalUser $user -Password (ConvertTo-SecureString $pass -AsPlainText -Force) | Out-Null
Add-LocalGroupMember Administrators -Member $user
& $test start $user $pass "$env:WINDIR\System32\cmd.exe" '/c exit'   # makes the account's profile
Start-Sleep 5
$bad = 0
foreach ($how in 'user', 'label') { foreach ($mode in 'off', 'on') {
  $roaming = if ($how -eq 'user') { "C:\Users\$user\AppData\Roaming" } else { $env:APPDATA }
  $local = if ($how -eq 'user') { "C:\Users\$user\AppData\Local" } else { $env:LOCALAPPDATA }
  New-Item -ItemType Directory -Force "$roaming\NoCap" | Out-Null
  Set-Content "$roaming\NoCap\settings.json" ('{"AdminShortcuts":' + $(if ($mode -eq 'on') { 'true' } else { 'false' }) + '}') -Encoding ascii
  icacls "$roaming\NoCap" /grant 'Everyone:(OI)(CI)F' /T | Out-Null
  Write-Host "#### $how"
  if ($how -eq 'user') { & $test start $user $pass $Exe '--startup' } else { & $test label $Exe '--startup' }
  & $test check $mode
  $bad += $LASTEXITCODE
  Get-Process NoCap -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep 1
  Get-Content "$local\NoCap\logs\nocap.log" -Tail 12
} }
if ($bad) { throw "$bad check(s) failed" }
