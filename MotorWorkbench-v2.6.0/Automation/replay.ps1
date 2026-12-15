param(
    [Parameter(Mandatory=$true)][string]$Run,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$Exe=(Join-Path (Split-Path $PSScriptRoot -Parent) 'MotorWorkbench.exe')
)
# Windows PowerShell 5.1. Reuse the exact decoder embedded in the desktop build.
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath $Run).Path
$meta=Get-Content -LiteralPath (Join-Path $dir 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$end=Join-Path $dir 'result.json'
$stop='INCOMPLETE'
if(Test-Path -LiteralPath $end){
    $result=Get-Content -LiteralPath $end -Raw -Encoding UTF8 | ConvertFrom-Json
    $stop=$result.stop
    Write-Output ($result | ConvertTo-Json -Compress)
} else { Write-Warning 'No result.json. Only the readable prefix is available.' }
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe).Path)
$method=$asm.GetType('MotorWorkbench.ArchiveReplay',$true).GetMethod('Telemetry',[Reflection.BindingFlags]'Static,NonPublic')
$frames=$method.Invoke($null,@($dir))
$path=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$file=[IO.File]::Open($path,'CreateNew','Write','None')
$count=0
try {
    $writer=[IO.StreamWriter]::new($file,[Text.Encoding]::UTF8)
    $writer.WriteLine('simulated,stop,boot_id,run_id,tick_ms,stage,fault,torque_mNm,torque_age_ms,angle_mdeg,angle_age_ms,motor_mA,speed_mrpm,out_cmd_mV,out_measured_mV')
    foreach($batch in $frames){
        foreach($s in $batch.Samples){
            $angle=if($s.AngleAgeMs -ne 65535){$s.AngleMilliDegrees}else{''}
            $writer.WriteLine((@($meta.simulated,$stop,$batch.BootId,$batch.RunId,$s.TickMs,$s.Stage,$s.Fault,$s.TorqueMilliNm,$s.TorqueAgeMs,$angle,$s.AngleAgeMs,$s.MotorCurrentMilliA,$s.SpeedMilliRpm,$s.DacCommandMilliV,$s.DacMeasuredMilliV) -join ','))
            $count++
        }
    }
    if(!$count){throw 'No telemetry samples'}
} catch {
    Write-Warning "Partial output at $path"
    throw
} finally {
    if($writer){$writer.Dispose()}
    $file.Dispose()
}
Write-Output "Decoded $count samples to $path"
