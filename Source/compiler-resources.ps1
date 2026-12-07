# Arguments shared by the shipping executable and the STA regression host.
foreach ($item in Get-ChildItem (Join-Path $PSScriptRoot 'Experiments') -Filter manifest.json -Recurse -File) {
    "/resource:$($item.FullName),MotorWorkbench.Experiments.$($item.Directory.Name).json"
}
foreach ($item in Get-ChildItem (Join-Path $PSScriptRoot 'Experiments') -Filter *.py -Recurse -File) {
    "/resource:$($item.FullName),MotorWorkbench.Script.$($item.Directory.Name).$($item.Name)"
}
"/resource:$PSScriptRoot/Profiles/joint-modules.json,MotorWorkbench.Modules.json"
$wvRoot = Join-Path $PSScriptRoot '.deps/Microsoft.Web.WebView2.1.0.2903.40'
foreach ($wvName in 'Microsoft.Web.WebView2.Core','Microsoft.Web.WebView2.WinForms') {
    $wvDll = Join-Path $wvRoot "lib/net462/$wvName.dll"
    if (!(Test-Path -LiteralPath $wvDll)) { throw "Missing WebView2 assembly: $wvDll" }
    "/reference:$wvDll"
    "/resource:$wvDll,MotorWorkbench.$wvName.dll"
}
$wvLoader = Join-Path $wvRoot 'runtimes/win-x64/native/WebView2Loader.dll'
if (!(Test-Path -LiteralPath $wvLoader)) { throw "Missing WebView2Loader.dll: $wvLoader" }
"/resource:$wvLoader,MotorWorkbench.WebView2Loader.dll"
$uiHtml = Join-Path $PSScriptRoot 'ui.html'
if (!(Test-Path -LiteralPath $uiHtml)) { throw "Missing built web UI: $uiHtml" }
"/resource:$uiHtml,MotorWorkbench.ui.html"
