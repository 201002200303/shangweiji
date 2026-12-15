$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'sources.ps1')
$files = @(Get-WorkbenchSources)
foreach ($directory in 'Experiments','Profiles','gui-tests','web-ui/src') {
    $files += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $directory) -Recurse -File |
        Where-Object { $_.FullName -notmatch '__pycache__' }
}
foreach ($name in 'ui.html','build.ps1','gui-verify.ps1','compiler-resources.ps1','app.manifest','sources.ps1','gui-inputs.ps1') {
    $files += Get-Item -LiteralPath (Join-Path $PSScriptRoot $name)
}
$lines = foreach ($item in ($files | Sort-Object FullName -Unique)) {
    $item.FullName.Substring($PSScriptRoot.Length).Replace('\','/') + ' ' + (Get-FileHash -LiteralPath $item.FullName).Hash
}
$sha = [Security.Cryptography.SHA256]::Create()
try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))) }
finally { $sha.Dispose() }
