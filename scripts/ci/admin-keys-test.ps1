# Runs admin-keys-test.cs against a built NoCap.exe, with the setting off (Windows withholds the key) and on.
# NoCap runs as a second local administrator, whose sign-in gets normal rights as a person's does; the runner's own account
# has full rights only. For a throwaway CI desktop only: it adds that account and turns off Snipping Tool's PrtScn.
param([Parameter(Mandatory)] [string] $Exe)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
$work = Join-Path $env:RUNNER_TEMP 'admin-keys'
New-Item -ItemType Directory -Force $work | Out-Null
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
$roaming = "C:\Users\$user\AppData\Roaming\NoCap"
New-Item -ItemType Directory -Force $roaming | Out-Null
$bad = 0
foreach ($mode in 'off', 'on') {
  Set-Content "$roaming\settings.json" ('{"AdminShortcuts":' + $(if ($mode -eq 'on') { 'true' } else { 'false' }) + '}') -Encoding ascii
  icacls $roaming /grant 'Everyone:(OI)(CI)F' /T | Out-Null
  & $test start $user $pass $Exe '--startup'
  $bad += $LASTEXITCODE
  & $test check $mode
  $bad += $LASTEXITCODE
  Get-Process NoCap -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep 1
}
Get-Content "C:\Users\$user\AppData\Local\NoCap\logs\nocap.log" -Tail 25
if ($bad) { throw "$bad check(s) failed" }
