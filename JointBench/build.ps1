param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The .NET Framework 4.8 compiler is required.' }
$sourceDependency = Join-Path $PSScriptRoot '../Source/.deps/AntdUI.2.4.19/lib/net48/AntdUI.dll'
$vendoredDependency = Join-Path $PSScriptRoot 'vendor/AntdUI.dll'
$dll = if (Test-Path -LiteralPath $vendoredDependency) { $vendoredDependency } else { $sourceDependency }
$expected = '27454D9841E6F03B8341C018CB1AE9BBA590AF9F0D201FF9C5EB7697F9C77E2B'
if (!(Test-Path -LiteralPath $dll) -or (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expected) {
    throw 'AntdUI 2.4.19 is missing or its checksum differs.'
}
$scottPlotDll = Join-Path $PSScriptRoot 'vendor/ScottPlot.dll'
$scottPlotWinFormsDll = Join-Path $PSScriptRoot 'vendor/ScottPlot.WinForms.dll'
if (!(Test-Path -LiteralPath $scottPlotDll) -or !(Test-Path -LiteralPath $scottPlotWinFormsDll)) {
    throw 'ScottPlot 4.1.74 DLLs are missing in vendor/.'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$outputExe = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'JointBench-v2.1.0.exe'
$sources = @(
    Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName
    Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Protocol') -Filter '*.cs' -File | ForEach-Object FullName
)
& $compiler /nologo /target:winexe /main:JointBench.Bootstrap /codepage:65001 /optimize+ `
    "/win32manifest:$PSScriptRoot/app.manifest" "/out:$outputExe" /reference:System.Windows.Forms.dll `
    /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:System.Net.dll `
    "/reference:$dll" "/reference:$scottPlotDll" "/reference:$scottPlotWinFormsDll" `
    "/resource:$dll,JointBench.AntdUI.dll" `
    "/resource:$scottPlotDll,JointBench.ScottPlot.dll" `
    "/resource:$scottPlotWinFormsDll,JointBench.ScottPlot.WinForms.dll" `
    "/resource:$PSScriptRoot/licenses/Apache-2.0.txt,JointBench.Apache-2.0.txt" `
    "/resource:$PSScriptRoot/licenses/THIRD-PARTY-NOTICES.txt,JointBench.THIRD-PARTY-NOTICES.txt" $sources
if ($LASTEXITCODE -ne 0) { throw 'JointBench compilation failed.' }
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($outputExe)
if ($version.FileVersion -ne '2.1.0.0' -or $version.ProductVersion -ne '2.1.0') { throw 'EXE version mismatch.' }
Write-Output $outputExe
