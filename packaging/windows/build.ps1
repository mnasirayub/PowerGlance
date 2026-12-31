# Builds dist\PowerGlance.exe and dist\PowerGlance-Setup-<version>.exe.
# The compiler is part of Windows. The installer needs Inno Setup 6:  winget install JRSoftware.InnoSetup
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$version = (Get-Content "$root\VERSION" -Raw).Trim()
$dist = "$root\dist"
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force $dist | Out-Null

$info = "$dist\AssemblyInfo.cs"
@"
using System.Reflection;
using System.Runtime.Versioning;
[assembly: AssemblyTitle("PowerGlance")]
[assembly: AssemblyProduct("PowerGlance")]
[assembly: AssemblyDescription("Battery levels of wireless devices in the tray")]
[assembly: AssemblyCopyright("Muhammad Nasir Ayub, GPL-3.0")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
"@ | Set-Content $info -Encoding UTF8

$references = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Xaml.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\UIAutomationTypes.dll' | ForEach-Object { "/reference:$framework\$_" }
$sources = @((Get-ChildItem "$root\src" -Filter *.cs).FullName) + "$PSScriptRoot\Program.cs" + $info
& "$framework\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 "/out:$dist\PowerGlance.exe" `
    "/win32icon:$root\assets\powerglance.ico" "/win32manifest:$PSScriptRoot\app.manifest" $references $sources
if ($LASTEXITCODE) { throw 'Compiling failed' }
Remove-Item $info
if ($NoInstaller) { return }

$iscc = @((Get-Command iscc.exe -ErrorAction SilentlyContinue).Source, "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }
& $iscc /Qp "/DAppVersion=$version" "$PSScriptRoot\PowerGlance.iss"
if ($LASTEXITCODE) { throw 'Building the installer failed' }
