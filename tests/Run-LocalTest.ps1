param([string]$Exe=(Join-Path $PSScriptRoot 'app\WelfareAudit.Desktop.exe'),[string]$Report=(Join-Path $PSScriptRoot 'WelfareAudit-TestResult.json'))
$ErrorActionPreference='Stop'
$Report=[IO.Path]::GetFullPath($Report)
function Write-Failure([string]$message){
  @{schema=1;test='WelfareAudit local compatibility';result='FAIL';error=@{stage='launcher';message=$message}} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $Report -Encoding UTF8
}
Write-Failure 'Test did not complete.'
try{
  $worker=Join-Path $PSScriptRoot 'LocalCompatibility.ps1'
  $Exe=[IO.Path]::GetFullPath($Exe)
  $args=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"{0}"' -f $worker),'-Exe',('"{0}"' -f $Exe),'-Report',('"{0}"' -f $Report))
  $p=New-Object System.Diagnostics.Process
  $p.StartInfo.FileName=Join-Path $PSHOME 'powershell.exe'
  $p.StartInfo.Arguments=$args -join ' '
  $p.StartInfo.UseShellExecute=$false
  if(!$p.Start()){throw 'Worker failed to start'}
  $null=$p.Handle
  if(!$p.WaitForExit(180000)){
    & "$env:SystemRoot\System32\taskkill.exe" /PID $p.Id /T /F | Out-Null
    Write-Failure 'Timeout: the test did not finish within 180 seconds.'
    exit 1
  }
  $r=Get-Content -LiteralPath $Report -Raw -Encoding UTF8 | ConvertFrom-Json
  $code=$p.ExitCode
  Write-Host "Worker exit code: $code; JSON verdict: $($r.result)"
  $r | Add-Member -NotePropertyName workerExitCode -NotePropertyValue $code -Force
  if($null -eq $code -or $code -ne 0 -or $r.result -ne 'PASS'){
    if($r.result -eq 'PASS'){
      $r.result='FAIL'
      $r.error=@{stage='launcher';message="Worker exit code and JSON verdict disagree: $code"}
    }
    $r | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Report -Encoding UTF8
    Write-Host 'FAIL - submit WelfareAudit-TestResult.json';exit 1
  }
  $r | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Report -Encoding UTF8
  Write-Host 'PASS - submit WelfareAudit-TestResult.json'
  exit 0
}catch{Write-Failure 'Could not launch or read automated test result.';exit 1}
