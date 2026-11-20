$ErrorActionPreference = 'Stop'
$version = '2.4.19'
$dll = Join-Path $PSScriptRoot ".deps/AntdUI.$version/lib/net48/AntdUI.dll"
$existing = Join-Path (Split-Path $PSScriptRoot -Parent) "packages/AntdUI.$version/lib/net48/AntdUI.dll"
if (!(Test-Path -LiteralPath $dll)) {
    if (Test-Path -LiteralPath $existing) {
        New-Item -ItemType Directory -Force (Split-Path $dll -Parent) | Out-Null
        Copy-Item -LiteralPath $existing -Destination $dll
    } else {
        $directory = Join-Path $PSScriptRoot ".deps/AntdUI.$version"
        New-Item -ItemType Directory -Force $directory | Out-Null
        $zip = Join-Path $directory 'package.zip'
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/antdui/$version/antdui.$version.nupkg" -OutFile $zip
        Expand-Archive -LiteralPath $zip -DestinationPath $directory -Force
    }
}
if ((Get-Item -LiteralPath $dll).VersionInfo.FileVersion -ne "$version.0") { throw 'AntdUI dependency version mismatch.' }
$expectedHash = '27454D9841E6F03B8341C018CB1AE9BBA590AF9F0D201FF9C5EB7697F9C77E2B'
if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expectedHash) { throw 'AntdUI dependency checksum mismatch.' }
Write-Output $dll
