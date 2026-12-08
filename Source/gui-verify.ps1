param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'validation\gui-acceptance'))
$ErrorActionPreference = 'Stop'

# Build the shipping executable.
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory (Split-Path $PSScriptRoot -Parent)
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$env:MWB_TEST_DATA=Join-Path $env:TEMP ("mwb-gui-"+[guid]::NewGuid().ToString("N"))
$exePath = Join-Path (Split-Path $PSScriptRoot -Parent) 'MotorWorkbench-v2.2.2.exe'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

# 2. Compile GuiRunner.exe (real desktop window + HTTP/API + Screenshot acceptance)
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$wpf = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/WPF'
$guiExe = Join-Path $OutputDirectory 'GuiRunner.exe'
& $csc /nologo /target:exe /codepage:65001 /optimize+ "/out:$guiExe" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll `
    "/reference:$wpf\WindowsBase.dll" `
    "/reference:$wpf\UIAutomationClient.dll" `
    "/reference:$wpf\UIAutomationTypes.dll" `
    (Join-Path $PSScriptRoot 'gui-tests\GuiRunner.cs')
if ($LASTEXITCODE -ne 0) { throw 'GuiRunner compilation failed.' }

# Run desktop acceptance with the virtual H723 board and CAN transport.
& $guiExe $exePath $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw 'Desktop GUI acceptance failed.' }
Write-Output "PASS gui-verify report: $(Join-Path $OutputDirectory 'report.html')"
