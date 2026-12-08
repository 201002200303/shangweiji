param([string]$OutputDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$outputExe = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'MotorWorkbench-v2.2.1.exe'
. (Join-Path $PSScriptRoot 'sources.ps1')
$resources = & (Join-Path $PSScriptRoot 'compiler-resources.ps1')
$sources = @(Get-WorkbenchSources | ForEach-Object FullName)
& $compiler /nologo /optimize+ /target:winexe /main:MotorWorkbench.Bootstrap /codepage:65001 "/win32manifest:$PSScriptRoot/app.manifest" "/out:$outputExe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:Microsoft.VisualBasic.dll /reference:System.Web.Extensions.dll @resources @sources
if ($LASTEXITCODE -ne 0) { throw 'MotorWorkbench compilation failed.' }
$version = (Get-Item -LiteralPath $outputExe).VersionInfo
if ($version.ProductVersion -ne '2.2.1' -or $version.FileVersion -ne '2.2.1.0' -or
    [Reflection.AssemblyName]::GetAssemblyName($outputExe).Version.ToString() -ne '2.2.1.0') { throw 'Version mismatch.' }
Copy-Item -LiteralPath $outputExe -Destination (Join-Path $OutputDirectory 'MotorWorkbench.exe') -Force
"PASS build $outputExe assembly=2.2.1.0 product=2.2.1"
