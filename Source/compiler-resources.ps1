# Arguments shared by the shipping executable and the STA regression host.
$ui = & (Join-Path $PSScriptRoot 'restore-ui.ps1')
"/reference:$ui"
"/resource:$ui,MotorWorkbench.AntdUI.dll"
foreach ($name in 'ScottPlot','ScottPlot.WinForms') {
    $file = Join-Path $PSScriptRoot "vendor/$name.dll"
    if ((Get-Item -LiteralPath $file).VersionInfo.FileVersion -ne '4.1.74.0') { throw "Unexpected version in $file" }
    "/reference:$file"
    "/resource:$file,MotorWorkbench.$name.dll"
}
foreach ($name in 'Apache-2.0.txt','THIRD-PARTY-NOTICES.txt','ScottPlot-MIT.txt') {
    "/resource:$PSScriptRoot/licenses/$name,MotorWorkbench.$name"
}
