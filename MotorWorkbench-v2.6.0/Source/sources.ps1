# One allowlist for production compilation, regression and source distribution.
$moduleRoots = @('Host','Application','Planning','Runtime','Devices','Control','Recording','Domain','Acquisition','AnalysisHost')
function Get-WorkbenchSources {
    Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter *.cs
    foreach ($module in $moduleRoots) {
        $dir = Join-Path $PSScriptRoot $module
        if (Test-Path -LiteralPath $dir) {
            Get-ChildItem -LiteralPath $dir -File -Filter *.cs -Recurse |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj|tests|vendor|node_modules)[\\/]' } |
                Sort-Object FullName
        }
    }
}
