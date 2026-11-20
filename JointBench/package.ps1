param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$release = 'JointBench-v2.1.0'
$exe = Join-Path $OutputDirectory "$release.exe"
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion -ne '2.1.0') {
    throw 'Build the v2.1.0 release EXE before packaging.'
}
$documents = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'README_*.txt' -File | Sort-Object Name)
if ($documents.Count -ne 3) { throw 'Expected the three release README files.' }
$localRules = Join-Path $PSScriptRoot 'AGENTS.md'
$rules = if (Test-Path -LiteralPath $localRules) { $localRules } else { Join-Path $PSScriptRoot '../AGENTS.md' }
$localDll = Join-Path $PSScriptRoot 'vendor/AntdUI.dll'
$dll = if (Test-Path -LiteralPath $localDll) { $localDll } else { Join-Path $PSScriptRoot '../Source/.deps/AntdUI.2.4.19/lib/net48/AntdUI.dll' }
$expected = '27454D9841E6F03B8341C018CB1AE9BBA590AF9F0D201FF9C5EB7697F9C77E2B'
if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expected) { throw 'AntdUI checksum mismatch.' }
$scottPlotDll = Join-Path $PSScriptRoot 'vendor/ScottPlot.dll'
$scottPlotWinFormsDll = Join-Path $PSScriptRoot 'vendor/ScottPlot.WinForms.dll'

function Add-Entry($File, $Entry) {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $archive, $File, $Entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
}

$zip = Join-Path $OutputDirectory "$release.zip"
$tempZip = $zip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    $archive = [IO.Compression.ZipFile]::Open($tempZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        Add-Entry $exe "$release.exe"
        foreach ($document in $documents) {
            Add-Entry $document.FullName $document.Name
            Add-Entry $document.FullName ('Source/' + $document.Name)
        }
        foreach ($source in (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File)) {
            Add-Entry $source.FullName ('Source/' + $source.Name)
        }
        foreach ($name in @('build.ps1', 'package.ps1', 'app.manifest')) {
            Add-Entry (Join-Path $PSScriptRoot $name) ('Source/' + $name)
        }
        foreach ($folder in @('Protocol', 'licenses')) {
            foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $folder) -File)) {
                Add-Entry $file.FullName "Source/$folder/$($file.Name)"
                if ($folder -eq 'licenses') { Add-Entry $file.FullName "licenses/$($file.Name)" }
            }
        }
        Add-Entry $rules 'Source/AGENTS.md'
        Add-Entry $dll 'Source/vendor/AntdUI.dll'
        Add-Entry $scottPlotDll 'Source/vendor/ScottPlot.dll'
        Add-Entry $scottPlotWinFormsDll 'Source/vendor/ScottPlot.WinForms.dll'
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $tempZip -Destination $zip -Force
} finally {
    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip }
}
foreach ($file in @($exe, $zip)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$file.sha256", $hash + '  ' + [IO.Path]::GetFileName($file) + [Environment]::NewLine)
}
Write-Output (Resolve-Path -LiteralPath $zip).Path
