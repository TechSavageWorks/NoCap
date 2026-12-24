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
$bad = 0
foreach ($mode in 'off', 'on') {
  Set-Content "$env:APPDATA\NoCap\settings.json" ('{"AdminShortcuts":' + $(if ($mode -eq 'on') { 'true' } else { 'false' }) + '}') -Encoding ascii
  # a task with limited rights starts NoCap the way a person's desktop does, not as administrator like this script
  $action = New-ScheduledTaskAction -Execute $Exe -Argument '--startup'
  $who = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
  Register-ScheduledTask NoCapAdminKeysTest -Action $action -Principal $who -Force | Out-Null
  Start-ScheduledTask NoCapAdminKeysTest
  & $test check $mode
  $bad += $LASTEXITCODE
  Unregister-ScheduledTask NoCapAdminKeysTest -Confirm:$false
  Get-Process NoCap -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep 1
}
Get-Content "$env:LOCALAPPDATA\NoCap\logs\nocap.log" -Tail 25
if ($bad) { throw "$bad check(s) failed" }
