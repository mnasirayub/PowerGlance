# PowerGlance: shows the battery level of wireless devices in the Windows tray.
#   .\PowerGlance.ps1            start (or open the panel if it is already running)
#   .\PowerGlance.ps1 -Quiet     start without opening the panel
#   .\PowerGlance.ps1 -Scan      print what every reader finds, then exit
#   .\PowerGlance.ps1 -Test      run the self-checks, then exit
# Needs Windows PowerShell 5.1 (powershell.exe), which is part of Windows.
param([switch]$Quiet, [switch]$Scan, [switch]$Test)
$ErrorActionPreference = 'Stop'

Add-Type -Path (Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter *.cs).FullName -ReferencedAssemblies `
    System.Core, System.Drawing, System.Windows.Forms, System.Web.Extensions, WindowsBase, PresentationCore, PresentationFramework, System.Xaml, UIAutomationTypes

if ($Test) { [PowerGlance.SelfTest]::Run(); return }
if ($Scan) { [PowerGlance.Launcher]::Scan(); return }

[PowerGlance.Launcher]::StartupCommand = 'powershell.exe -NoProfile -WindowStyle Hidden -File "{0}" -Quiet' -f $PSCommandPath
[PowerGlance.Launcher]::Run($Quiet)
