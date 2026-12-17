param()
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'check-versions.ps1')
$release = 'MotorWorkbench-v3.0.0'
$proofPath=Join-Path $PSScriptRoot 'validation/gui-acceptance/verified.json'
if (!(Test-Path -LiteralPath $proofPath)) { throw 'Missing GUI evidence. Run gui-verify.ps1 before packaging.' }
$proof=Get-Content -LiteralPath $proofPath -Raw -Encoding UTF8 | ConvertFrom-Json
$reportPath=Join-Path $PSScriptRoot 'validation/gui-acceptance/report.html'
$report=[IO.File]::ReadAllText($reportPath)
if ($proof.release -ne $release -or $proof.report -ne (Get-FileHash $reportPath).Hash -or
    !$report.Contains($release.Replace('-v',' v')+' GUI') -or !$report.Contains("class='badge pass'>ALL PASS") -or
    $proof.inputs -ne (& "$PSScriptRoot/gui-inputs.ps1")) {
    throw 'GUI acceptance evidence does not match this release. Run gui-verify.ps1.'
}
& (Join-Path $PSScriptRoot 'build.ps1')
$zipName = "$release.zip"
$files = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
function Add-File([string]$name,[string]$file) {
    $files.Add($name.Replace('\','/'),(Get-Item -LiteralPath $file).FullName)
}
function Add-Tree([string]$prefix, [string]$directory) {
    $directory = (Resolve-Path -LiteralPath $directory).Path
    foreach ($item in (Get-ChildItem -LiteralPath $directory -Recurse -File -Force)) {
        if ($item.FullName -match '[\\/](__pycache__|\.build[^\\/]*)[\\/]') { continue }
        Add-File ($prefix+'/'+$item.FullName.Substring($directory.Length+1)) $item.FullName
    }
}
$docs = 'README_1_开发_v3.0.0.txt','README_2_版本记录_v3.0.0.txt','README_3_版本清单_v3.0.0.txt'
foreach ($name in $docs + @('BUILD.txt','README.md','AGENT_START_HERE.md','使用说明.md')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $root $name) -Force
    Add-File $name (Join-Path $root $name)
}
foreach ($name in $docs) {
    Add-File ("Source/" + $name) (Join-Path $PSScriptRoot $name)
}
foreach ($name in @("$release.exe",'MotorWorkbench.exe')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $root $name) -Force
    Add-File $name (Join-Path $root $name)
}
Add-File 'AGENTS.md' (Join-Path $root 'AGENTS.md')
if ((Get-FileHash "$root/AGENTS.md").Hash -ne (Get-FileHash "$PSScriptRoot/AGENTS.md").Hash) {throw 'Source/AGENTS.md differs from root'}
foreach ($item in (Get-ChildItem -LiteralPath $PSScriptRoot -File -Force)) {
    if ($item.Name -match '^(SHA256SUMS|README_[123]_.*_v\d|last-trial\.)' -or $item.Extension -in '.exe','.zip','.sha256') { continue }
    if ($item.Extension -notin ".cs",".ps1",".manifest" -and $item.Name -notin "ui.html","AGENTS.md","README.md","AGENT_START_HERE.md","BUILD.txt","使用说明.md") { continue }
    Add-File ("Source/"+$item.Name) $item.FullName
}
. (Join-Path $PSScriptRoot 'sources.ps1')
foreach ($dir in $moduleRoots) { if (Test-Path (Join-Path $PSScriptRoot $dir)) { Add-Tree "Source/$dir" "$PSScriptRoot/$dir" } }
foreach ($dir in 'Profiles','Automation','Experiments','docs','board','tests','gui-tests','web-ui/src','web-ui/tests') {
    Add-Tree "Source/$dir" "$PSScriptRoot/$dir"
}
& {
    Add-File 'Source/validation/gui-acceptance/verified.json' $proofPath
    $evidence = 'validation/gui-acceptance'
    Add-File "Source/$evidence/report.html" "$PSScriptRoot/$evidence/report.html"
    foreach ($match in [regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/$evidence/report.html"), '[a-zA-Z0-9_-]+\.png') | Sort-Object Value -Unique) {
        Add-File "Source/$evidence/$($match.Value)" "$PSScriptRoot/$evidence/$($match.Value)"
    }
    foreach ($html in '16_thermal_fixed.html','17_thermal_target.html','29_thermal_rotary_fixed.html','30_thermal_rotary_target.html') {
        Add-File "Source/$evidence/$html" "$PSScriptRoot/$evidence/$html"
    }
    foreach ($csv in 'acceptance_run.csv','acceptance_auto_load.csv') {
        Add-File "Source/$evidence/$csv" "$PSScriptRoot/$evidence/$csv"
    }
}
foreach ($required in 'mwb.py','encos-bench/SKILL.md','AGENT_PROMPT.md','README.md','replay.ps1') {
    if (!(Test-Path -LiteralPath "$PSScriptRoot/Automation/$required" -PathType Leaf)) { throw "Missing Automation/$required" }
}
Add-Tree 'Automation' "$PSScriptRoot/Automation"
Add-File 'Source/web-ui/dist/index.html' "$PSScriptRoot/ui.html"
foreach ($wvFile in 'web-ui/package.json','web-ui/package-lock.json','web-ui/vite.config.ts','web-ui/tsconfig.json','web-ui/tailwind.config.js','web-ui/postcss.config.js','web-ui/index.html') {
    Add-File "Source/$wvFile" "$PSScriptRoot/$wvFile"
}
foreach ($wvRel in '.deps/Microsoft.Web.WebView2.1.0.2903.40/lib/net462/Microsoft.Web.WebView2.Core.dll',
                   '.deps/Microsoft.Web.WebView2.1.0.2903.40/lib/net462/Microsoft.Web.WebView2.WinForms.dll',
                   '.deps/Microsoft.Web.WebView2.1.0.2903.40/runtimes/win-x64/native/WebView2Loader.dll',
                   '.deps/Microsoft.Web.WebView2.1.0.2903.40/LICENSE.txt',
                   '.deps/Microsoft.Web.WebView2.1.0.2903.40/NOTICE.txt') {
    Add-File ("Source/" + $wvRel) (Join-Path $PSScriptRoot $wvRel)
}
$notice = 'licenses/THIRD-PARTY-NOTICES.txt'
New-Item -ItemType Directory -Force (Join-Path $root 'licenses') | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/$notice" -Destination "$root/$notice" -Force
Add-File $notice "$PSScriptRoot/$notice"
Add-File "Source/$notice" "$PSScriptRoot/$notice"
# Include all firmware sources, board tools and the validation snapshots shipped with this tree.
Add-Tree 'Firmware_H723' "$root/Firmware_H723"
$utf8 = [Text.UTF8Encoding]::new($false)
$path = Join-Path $root $zipName
$temp = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
$lines = [Collections.Generic.List[string]]::new()
try {
    $archive = [IO.Compression.ZipFile]::Open($temp, 'Create')
    try {
        foreach ($file in $files.GetEnumerator()) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.Value,$file.Key) | Out-Null
            $lines.Add((Get-FileHash -LiteralPath $file.Value).Hash.ToLowerInvariant()+'  '+$file.Key)
        }
        $entry = $archive.CreateEntry('SHA256SUMS.txt')
        $writer = [IO.StreamWriter]::new($entry.Open(),$utf8)
        try {foreach ($line in $lines) { $writer.WriteLine($line) }} finally {$writer.Dispose()}
    } finally { $archive.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        foreach ($line in $lines) {
            $parts = $line -split '  ',2
            $stream = $archive.GetEntry($parts[1]).Open()
            try { if ((Get-FileHash -InputStream $stream).Hash -ne $parts[0]) { throw "ZIP hash mismatch $($parts[1])" } }
            finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
    if ([IO.File]::Exists($path)) {
        $backup = $temp + '.previous'
        [IO.File]::Replace($temp,$path,$backup)
        [IO.File]::Delete($backup)
    } else { [IO.File]::Move($temp,$path) }
} finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
Copy-Item -LiteralPath $path -Destination (Join-Path $PSScriptRoot $zipName) -Force
$zipHash = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
foreach ($directory in $root,$PSScriptRoot) {
    $rows = foreach ($name in "$release.exe",'MotorWorkbench.exe',$zipName) {
        $hash=(Get-FileHash -LiteralPath (Join-Path $directory $name)).Hash.ToLowerInvariant()
        if ($name -eq $zipName -and $hash -ne $zipHash) {throw 'ZIP copy hash mismatch'}
        "$hash  $name"
    }
    [IO.File]::WriteAllLines((Join-Path $directory 'SHA256SUMS.txt'),[string[]]$rows,$utf8)
    [IO.File]::WriteAllText((Join-Path $directory "$zipName.sha256"),"$zipHash  $zipName`n",$utf8)
}
"PASS $zipName entries=$($lines.Count) verified sha256=$zipHash"
