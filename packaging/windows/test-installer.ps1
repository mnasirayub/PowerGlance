# Installs, starts, upgrades and removes PowerGlance on a throwaway computer (used by the GitHub workflow).
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This changes the installed copy of PowerGlance, so it only runs in CI.' }
$setup = (Get-ChildItem "$PSScriptRoot\..\..\dist\PowerGlance-Setup-*.exe").FullName
$exe = "$env:LOCALAPPDATA\Programs\PowerGlance\PowerGlance.exe"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Assert-That($ok, $what) { if ($ok) { "ok   $what" } else { throw "FAIL $what" } }
function Invoke-Program($file, $arguments) {
    $p = Start-Process $file $arguments -PassThru
    if (-not $p.WaitForExit(90000)) { $p.Kill(); throw "$file $arguments did not finish" }
    $p.ExitCode
}
function Get-StartEntry { (Get-ItemProperty $runKey).PSObject.Properties['PowerGlance'].Value }

Assert-That ((Invoke-Program $setup '/VERYSILENT /SUPPRESSMSGBOXES /TASKS=startup') -eq 0) 'installs without questions'
Assert-That (Test-Path $exe) 'program is in place'
Assert-That (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\PowerGlance.lnk") 'Start menu shortcut'
Assert-That ((Get-StartEntry) -eq "`"$exe`" -Quiet") 'starts with Windows'
Assert-That ((Invoke-Program $exe '-Test') -eq 0) 'self-checks pass'
& $exe -Scan | Out-Host

$app = Start-Process $exe '-Quiet' -PassThru
Start-Sleep 5
Assert-That (-not $app.HasExited) 'tray app keeps running'
Assert-That ((Invoke-Program $exe '-Quiet') -eq 0) 'second start hands over to the first'
Assert-That ((Invoke-Program $setup '/VERYSILENT /SUPPRESSMSGBOXES') -eq 0) 'upgrades while the app is running'
Assert-That $app.WaitForExit(5000) 'upgrade closed the old copy'

$app = Start-Process $exe '-Quiet' -PassThru
Start-Sleep 3
$uninstaller = "$env:LOCALAPPDATA\Programs\PowerGlance\unins000.exe"
Assert-That ((Invoke-Program $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES') -eq 0) 'uninstalls while the app is running'
for ($i = 0; $i -lt 20 -and (Test-Path $exe); $i++) { Start-Sleep -Milliseconds 500 }
Assert-That (-not (Test-Path $exe)) 'program is removed'
Assert-That ($null -eq (Get-StartEntry)) 'start entry is removed'
