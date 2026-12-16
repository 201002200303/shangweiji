param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'validation\gui-acceptance'))
$ErrorActionPreference = 'Stop'

$inputs = & "$PSScriptRoot/gui-inputs.ps1"
# Build in the test workspace so the release executable can stay open during acceptance.
$env:MWB_TEST_DATA=Join-Path $env:TEMP ("mwb-gui-"+[guid]::NewGuid().ToString("N"))
$buildDirectory = Join-Path $env:MWB_TEST_DATA 'build'
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $buildDirectory -GuiAcceptance
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exePath = Join-Path $buildDirectory 'MotorWorkbench-v2.7.0.exe'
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
if ($inputs -ne (& "$PSScriptRoot/gui-inputs.ps1")) { throw 'Source changed during GUI acceptance' }
@{
    release=[IO.Path]::GetFileNameWithoutExtension($exePath)
    inputs=$inputs
    report=(Get-FileHash -LiteralPath (Join-Path $OutputDirectory 'report.html')).Hash
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'verified.json') -Encoding UTF8
Write-Output "PASS gui-verify report: $(Join-Path $OutputDirectory 'report.html')"
