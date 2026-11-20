param([string]$Root = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding($false,$true)
function Require($pass,[string]$reason) { if (!$pass) { throw $reason } }
foreach ($software in 'Source','Firmware_H723') {
    $base = Join-Path $Root $software
    $handoff = [IO.File]::ReadAllText((Join-Path $base 'README_1_开发.txt'),$utf8)
    $record = [IO.File]::ReadAllText((Join-Path $base 'README_2_版本记录.txt'),$utf8)
    $list = [IO.File]::ReadAllLines((Join-Path $base 'README_3_版本清单.txt'),$utf8)
    $sections = [regex]::Matches($handoff,'(?m)^([1-7]) (项目概览|功能清单|实现原理|文件清单|开发日志|接手须知|已知限制与待办)\s*$')
    Require (($sections | ForEach-Object { $_.Groups[1].Value }) -join '' -eq '1234567') "$software handoff sections"
    $entries = @($list | Where-Object {$_ -match '^  v'})
    $history = ($record -split '(?m)^版本历史\s*$',2)[1] -split '(?m)^(?:旧发布标识附录|文档变更)\s*$',2
    $rows = [regex]::Matches($history[0],'(?m)^(v\d+\.\d+\.\d+)  (\d{4}-\d{2}-\d{2}) ')
    Require ($entries.Count -gt 0 -and $entries.Count -eq $rows.Count -and $list[0] -eq "版本总数 $($rows.Count)") "$software record count"
    $versions = @($rows | ForEach-Object { $_.Groups[1].Value })
    $latest = $versions[0]
    $date = $rows[0].Groups[2].Value
    Require ($list[1] -ceq "最新版本 $latest" -and $list[2] -eq "更新日期 $date" -and $record.StartsWith("当前版本 $latest") -and $record.Split([char]10)[1].Trim() -eq "发布日期 $date") "$software headers"
    $star = [Math]::Max(10,3 + ($versions | ForEach-Object Length | Measure-Object -Maximum).Maximum)
    for ($i=0; $i -lt $entries.Count; $i++) {
        $v = $versions[$i]
        $d = $rows[$i].Groups[2].Value
        $mark = if($i -eq 0){'*'}else{' '}
        $expected = ('  '+$v).PadRight($star)+$mark+'      '+$d
        Require ($entries[$i] -ceq $expected -and $expected.Length -le 40) "$software manifest row $i"
        if($i -gt 0){Require ([version]$versions[$i-1].Substring(1) -gt [version]$v.Substring(1)) "$software numeric order"}
    }
    Require (-not ($list | Where-Object Length -gt 40)) "$software line width"
    "PASS $software $latest histories=$($rows.Count) star=$($star+1) date=$($star+8) UTF-8"
}
