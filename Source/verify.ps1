param([string]$OutputDirectory = (Join-Path $env:TEMP ('motorworkbench-check-' + [guid]::NewGuid().ToString('N'))))
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$csc=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$resources = & (Join-Path $PSScriptRoot 'compiler-resources.ps1')
$sources=@(Get-ChildItem -LiteralPath $PSScriptRoot -Filter *.cs | ForEach-Object FullName) + @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter *.cs | ForEach-Object FullName)
& $csc /nologo /target:exe /main:MotorWorkbench.Regression /codepage:65001 "/out:$OutputDirectory/check.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:Microsoft.VisualBasic.dll /reference:System.Web.Extensions.dll @resources @sources
if ($LASTEXITCODE -ne 0) { throw 'Verification compilation failed' }
foreach ($arg in (Join-Path $PSScriptRoot 'board/vectors.txt'),'--board-ui') {
    & "$OutputDirectory/check.exe" $OutputDirectory $arg
    if ($LASTEXITCODE -ne 0) { throw "Regression failed ($arg)" }
}
Write-Output "PASS regression artifacts $OutputDirectory"
