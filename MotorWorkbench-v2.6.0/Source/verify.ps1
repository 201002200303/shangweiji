param([string]$OutputDirectory = (Join-Path $env:TEMP ('motorworkbench-check-' + [guid]::NewGuid().ToString('N'))), [switch]$Quick)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$csc=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
. (Join-Path $PSScriptRoot 'sources.ps1')
$resources = & (Join-Path $PSScriptRoot 'compiler-resources.ps1')
$sources=@(Get-WorkbenchSources | ForEach-Object FullName) + @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter *.cs | ForEach-Object FullName)
$entry = "MotorWorkbench.ModernRegression"
& $csc /nologo /target:exe "/main:$entry" /codepage:65001 "/out:$OutputDirectory/check.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:Microsoft.VisualBasic.dll /reference:System.Web.Extensions.dll @resources @sources
if ($LASTEXITCODE -ne 0) { throw 'Verification compilation failed' }
$checkArgs=@($OutputDirectory,(Join-Path $PSScriptRoot "board/vectors.txt"))
if ($Quick) { $checkArgs+='quick' }
& "$OutputDirectory/check.exe" @checkArgs
if ($LASTEXITCODE -ne 0) { throw "Regression failed" }
Write-Output "PASS regression artifacts $OutputDirectory"
