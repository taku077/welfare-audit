param([Parameter(Mandatory=$true)][string]$Exe,[Parameter(Mandatory=$true)][string]$Report)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$reportData=[ordered]@{schema=1;test='WelfareAudit local compatibility';result='FAIL';os=[Environment]::OSVersion.Version.ToString();is64BitOS=[Environment]::Is64BitOperatingSystem;checks=@();error=$null}
$script:p=$null;$script:appPid=$null;$data=$null;$testRoot=$null;$stage='initialization'
$watch=[Diagnostics.Stopwatch]::StartNew()
function Checkpoint([string]$name){
  $reportData.checks+=@([ordered]@{name=$name;result='PASS';elapsedMs=$watch.ElapsedMilliseconds})
  Write-Host "PASS: $name"
  $script:stage="after $name"
}
try {
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DesktopPlacement {
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [StructLayout(LayoutKind.Sequential)] public struct IoCounters {
   public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount;
   public ulong ReadTransferCount,WriteTransferCount,OtherTransferCount;
 }
 [DllImport("kernel32.dll",SetLastError=true)] public static extern bool GetProcessIoCounters(IntPtr h,out IoCounters counters);
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hDlg, int id);
 public delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc proc, IntPtr l);
 [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,System.Text.StringBuilder name,int size);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,System.Text.StringBuilder text,int size);
 public static IntPtr FindButton(IntPtr parent,int id) {
   IntPtr result=IntPtr.Zero;
   EnumChildWindows(parent,(h,l)=>{
     var cls=new System.Text.StringBuilder(128); GetClassName(h,cls,cls.Capacity);
     if(GetDlgCtrlID(h)==id && cls.ToString().Equals("Button",StringComparison.OrdinalIgnoreCase) && IsWindowVisible(h) && IsWindowEnabled(h)){result=h;return false;}
     return true;
   },IntPtr.Zero);
   return result;
 }
 public static string DescribeChildren(IntPtr parent) {
   var output=new System.Text.StringBuilder();
   EnumChildWindows(parent,(h,l)=>{
     if(IsWindowVisible(h)){
       var cls=new System.Text.StringBuilder(128);var label=new System.Text.StringBuilder(256);
       GetClassName(h,cls,cls.Capacity);GetWindowText(h,label,label.Capacity);
       output.AppendLine("id="+GetDlgCtrlID(h)+" class="+cls+" text="+label);
     }
     return true;
   },IntPtr.Zero);
   return output.ToString();
 }
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
}
'@
$null=[DesktopPlacement]::SetProcessDPIAware()
$Exe=(Resolve-Path $Exe).Path
$root=[System.Windows.Automation.AutomationElement]::RootElement
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('welfare-local-test-'+[Guid]::NewGuid())
$data=Join-Path $testRoot 'data'
$script:p=$null; $script:w=$null
function Start-App([string]$Month='2032-03',[string]$Preference='',[bool]$Resize=$true) {
  $arguments=@('--data-dir',('"{0}"' -f $data),'--month',$Month)
  if($Preference){$arguments+=@('--storage-preference',('"{0}"' -f $Preference))}
  $script:p=Start-Process $Exe -ArgumentList $arguments -PassThru
  $script:appPid=$script:p.Id
  $c=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,([int]$script:p.Id))
  for($i=0;$i -lt 60;$i++){
    $script:w=$root.FindFirst([System.Windows.Automation.TreeScope]::Children,$c)
    if($script:w){
      $area=[System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
      $handle=[IntPtr]$script:w.Current.NativeWindowHandle
      $width=[Math]::Min(1240,$area.Width-16)
      $height=[Math]::Min(850,$area.Height-16)
      if($Resize -and ![DesktopPlacement]::SetWindowPos($handle,[IntPtr]::Zero,$area.Left+8,$area.Top+8,$width,$height,0x0040)){throw 'Failed to position window'}
      $null=[DesktopPlacement]::SetForegroundWindow($handle)
      Start-Sleep -Milliseconds 400
      return
    }
    if($script:p.HasExited){throw 'Application exited during startup'}
    Start-Sleep -Milliseconds 500
  }
  throw 'Window not found'
}
function Process-Metrics {
  $script:p.Refresh()
  $io=New-Object DesktopPlacement+IoCounters
  if(![DesktopPlacement]::GetProcessIoCounters($script:p.Handle,[ref]$io)){throw 'Process I/O counters unavailable'}
  return [ordered]@{workingSetBytes=$script:p.WorkingSet64;privateBytes=$script:p.PrivateMemorySize64;cpuMs=$script:p.TotalProcessorTime.TotalMilliseconds;readBytes=$io.ReadTransferCount;writeBytes=$io.WriteTransferCount;writeOps=$io.WriteOperationCount}
}
function Find([string]$id){
  $c=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
  for($i=0;$i -lt 20;$i++){
    $el=$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$c)
    if($el){return $el}
    Start-Sleep -Milliseconds 150
  }
  throw "Control not found: $id"
}
function Click([string]$id){
  (Find $id).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  Start-Sleep -Milliseconds 300
}

function Wait-SaveComplete {
  $deadline=[DateTime]::UtcNow.AddSeconds(30)
  do {
    if((Find 'storageFooterMessage').Current.Name -like '*保存しました*'){return}
    Start-Sleep -Milliseconds 100
  }while([DateTime]::UtcNow -lt $deadline)
  throw 'Save completion was not confirmed'
}
function Set-Field([string]$id,[string]$value){
  $pattern=(Find $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
  if($pattern.Current.IsReadOnly){throw "Field is read-only: $id"}
  $pattern.SetValue($value)
  if($pattern.Current.Value -ne $value){throw "Input did not persist: $id"}
}
function Assert-Field([string]$id,[string]$value){
  $pattern=(Find $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
  if($pattern.Current.Value -ne $value){throw "Unexpected value: $id"}
}
function Assert-Text([string]$id,[string]$value){
  $actual=(Find $id).Current.Name
  if($actual -ne $value){throw "Unexpected text: $id expected [$value] got [$actual]"}
}

function Assert-StoragePath([string]$expected,[string]$pref){
  $deadline=[DateTime]::UtcNow.AddSeconds(15)
  do {
    $shown=(Find 'storagePath').Current.Name
    if($shown -ceq $expected -and [IO.File]::ReadAllText($pref) -ceq $expected){return}
    Start-Sleep -Milliseconds 250
  }while([DateTime]::UtcNow -lt $deadline)
  throw "Storage path did not follow rename without saving: $shown"
}
function Scroll-Pattern {
  return (Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
}
function Scroll-Position {
  $pattern=Scroll-Pattern
  if(!$pattern.Current.VerticallyScrollable){throw 'Expected a scrollable fixture page'}
  return [double]$pattern.Current.VerticalScrollPercent
}
function Set-ScrollPosition([double]$percent){
  $pattern=Scroll-Pattern
  if(!$pattern.Current.VerticallyScrollable){throw 'Expected a scrollable fixture page'}
  $pattern.SetScrollPercent(-1,$percent)
  Start-Sleep -Milliseconds 300
}
function Assert-ScrollPosition([double]$expected,[string]$label){
  $actual=Scroll-Position
  if([Math]::Abs($actual-$expected) -gt 0.75){throw "Scroll position mismatch: $label expected=$expected actual=$actual"}
}
function Stop-App {
  $script:p.Refresh()
  if(!$script:p.HasExited){
    if(!$script:p.CloseMainWindow()){throw 'Could not close application'}
    if(!$script:p.WaitForExit(15000)){throw 'Application failed to close cleanly'}
  }
}

  $osKey=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
  $reportData.windowsBuild=[string]$osKey.CurrentBuildNumber+'.'+[string]$osKey.UBR
  $reportData.windowsVersion=[string]$osKey.DisplayVersion
  $reportData.edition=[string]$osKey.EditionID
  $stage='distribution integrity'
  $dir=Split-Path -Parent $Exe
  $manifest=Get-Content (Join-Path $dir 'distribution-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  if(@($manifest.files).Count -ne 1 -or $manifest.files[0].path -ne 'WelfareAudit.Desktop.exe'){throw 'Expected exactly one standalone executable in the manifest'}
  $reportData.commit=$manifest.commit
  $reportData.sdk=$manifest.sdk
  $reportData.runtime=$manifest.runtime
  foreach($entry in $manifest.files){
    $file=Join-Path $dir $entry.path
    if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing distribution file: $($entry.path)"}
    if((Get-Item -LiteralPath $file).Length -ne $entry.bytes -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256){throw "Distribution integrity failure: $($entry.path)"}
  }
  $reportData.filesChecked=@($manifest.files).Count
  Checkpoint 'distribution integrity'
  $stage='startup'
  Start-App
  $null=Find 'notice';$null=Find 'overallVerdict'
  Checkpoint 'startup'
  $reportData.windowWidth=$script:w.Current.BoundingRectangle.Width
  $reportData.windowHeight=$script:w.Current.BoundingRectangle.Height
  Click 'nav3'
  Set-Field 'first' '45000'
  Set-Field 'second' '33000'
  Set-Field 'rent' '42000'
  Set-Field 'special' '1000'
  Set-Field 'city' '架空市'
  Checkpoint 'settings'
  foreach($id in @('changeStorage','openStorage','importStorage','restoreStorage','restoreLegacyMonth')){
    $el=Find $id
    if(!$el.Current.IsEnabled){throw "Storage action disabled: $id"}
    $null=$el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
  }

  Checkpoint 'storage-settings'
  Click 'nav1'
  Set-Field 'oMin' '121000'
  Set-Field 'ofGross' '24000'
  Set-Field 'ofTransit' '1300'
  Set-Field 'ofBasic' '16000'
  Set-Field 'sfGross' '24000'
  Set-Field 'sfTransit' '1300'
  Set-Field 'sfBasic' '16000'
  Set-Field 'saGross' '25900'
  Set-Field 'saTransit' '1300'
  Set-Field 'saBasic' '16000'
  Set-Field 'sPrevMin' '121000'
  Set-Field 'sPrevEstimate' '6700'
  Set-Field 'sAdjOverride' '-1900'
  Set-Field 'oAdj' '-1900'
  Set-Field 'oOther' '0'
  Set-Field 'sOther' '0'
  Set-Field 'oPostRecorded' '112400'
  Set-Field 'oExtra' '0'
  Set-Field 'sExtra' '0'
  Set-Field 'oTerm' '12300'
  Set-Field 'sTerm' '12300'
  Set-Field 'notice' '124700'
  # Verify circled-number labels against the official document structure.
  foreach($entry in @(
    @('notice','役所側：⑧ 支給額（総支給額）'),
    @('ofGross','役所側：① 常用収入見込額'),
    @('ofTransit','役所側：② 交通費控除'),
    @('ofBasic','役所側：③ 基礎控除（右は手動変更）'),
    @('ofInsurance','役所側：④ 雇用保険'),
    @('ofRecognized','役所側：⑤ 収入認定額（記載／手動変更）'),
    @('oaGross','役所側：① 常用収入'),
    @('oaTransit','役所側：② 交通費控除'),
    @('oaBasic','役所側：③ 基礎控除（右は手動変更）'),
    @('oaInsurance','役所側：④ 雇用保険'),
    @('oaRecognized','役所側：⑤ 収入認定額（記載／手動変更）'),
    @('oPrevMin','役所側：⑥ 最低生活費（前月）'),
    @('oPrevBefore','役所側：⑧ 変更前支給額（左記載）'),
    @('oAdjDetail','役所側：⑨ 精算額（記載／手動変更）')
  )){Assert-Text $entry[0] $entry[1]}
  # Forecast employment insurance must be included; empty remains zero.
  Set-Field 'ofInsurance' '100'
  Set-Field 'sfInsurance' '100'
  Assert-Text 'oEstimate' '6,600 円'
  Assert-Text 'sEstimate' '6,600 円'
  Assert-Text 'sTotal' '124,800 円'
  Set-Field 'ofInsurance' '0'
  Set-Field 'sfInsurance' '0'
  Set-Field 'saInsurance' '100'
  Assert-Text 'actualAmount' '実績収入認定額  8,500 円'
  Set-Field 'saInsurance' '0'
  Assert-Text 'sPost' '112,400 円'
  Assert-Text 'sTotal' '124,700 円'
  Assert-Text 'totalDiff' '0 円（一致）'
  Click 'nav1'
  $overviewScroll=Scroll-Pattern
  if($overviewScroll.Current.VerticallyScrollable){$overviewScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 300}
  Assert-Text 'overallVerdict' '一致'
  Assert-Text 'overallDiff' '差額：0 円'
  Assert-Text 'sSettlement' '-1,900 円'
  Assert-Text 'actualAmount' '実績収入認定額  8,600 円'
  # Navigation and headline verdict must be visible immediately; the approved
  # spacious content below them may require ordinary vertical scrolling.
  foreach($id in @('nav0','reportTab1','reportTab2','nav1','nav2','nav3','overallVerdict')){
    $el=Find $id
    $r=$el.Current.BoundingRectangle;$windowBounds=$script:w.Current.BoundingRectangle
    if($el.Current.IsOffscreen -or $r.IsEmpty -or $r.Top -lt $windowBounds.Top -or $r.Bottom -gt $windowBounds.Bottom -or $r.Left -lt $windowBounds.Left -or $r.Right -gt $windowBounds.Right){throw "Required headline element clipped: $id $r"}
  }
  function Assert-AuditReachable([string]$id){
    $pane=Find 'pageScroll'
    $sp=$pane.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if($sp.Current.VerticallyScrollable){$sp.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 150}
    for($step=0;$step -lt 60;$step++){
      $el=Find $id
      $r=$el.Current.BoundingRectangle;$view=$pane.Current.BoundingRectangle
      if(!$el.Current.IsOffscreen -and !$r.IsEmpty -and $r.Top -ge $view.Top -and $r.Bottom -le $view.Bottom -and $r.Left -ge $view.Left -and $r.Right -le $view.Right){return}
      if(!$sp.Current.VerticallyScrollable -or $sp.Current.VerticalScrollPercent -ge 100){break}
      $sp.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount,[System.Windows.Automation.ScrollAmount]::SmallIncrement)
      Start-Sleep -Milliseconds 100
    }
    throw "Required overview element not fully reachable by scrolling: $id"
  }
  foreach($id in @('oComputed','sComputed','settlementFormula')){Assert-AuditReachable $id}
  if($overviewScroll.Current.VerticallyScrollable){$overviewScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 200}

  Checkpoint 'monthly'
  Assert-AuditReachable 'postDiff'
  Assert-AuditReachable 'totalDiff'
  $auditScroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if((Find 'postDiff').Current.IsOffscreen -or (Find 'totalDiff').Current.IsOffscreen){throw 'Difference captions not visible together'}
  foreach($id in @('postDiff','totalDiff')){
    $dRect=(Find $id).Current.BoundingRectangle
    $labelRect=(Find ($id+'Label')).Current.BoundingRectangle
    $gap=$dRect.Left-$labelRect.Right
    if($dRect.IsEmpty -or $labelRect.IsEmpty -or [Math]::Abs(($dRect.Top+$dRect.Bottom-$labelRect.Top-$labelRect.Bottom)/2) -gt 3 -or $gap -lt 12 -or $gap -gt 72){throw "Difference result not adjacent to its upper caption: $id (gap=$gap)"}
  }
  if($auditScroll.Current.VerticallyScrollable){$auditScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 200}
  Checkpoint 'difference-caption-layout'
  Set-Field 'notice' '125700'
  Assert-Text 'overallVerdict' '不一致'
  Checkpoint 'monthly-mismatch'
  Set-Field 'notice' ''
  Assert-Text 'overallVerdict' '判定保留'
  Checkpoint 'monthly-pending'
  Set-Field 'notice' '124700'
  Assert-Text 'overallVerdict' '一致'
  Click 'jumpForecast'
  if((Find 'ofGross').Current.IsOffscreen){throw 'Forecast details not visible'}
  Checkpoint 'forecast'
  Click 'nav1'
  $overviewScroll=Scroll-Pattern
  if($overviewScroll.Current.VerticallyScrollable){$overviewScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 300}
  Click 'jumpActual'
  if((Find 'oaGross').Current.IsOffscreen){throw 'Settlement details not visible'}
  Checkpoint 'settlement'
  Click 'nav0'
  Click 'nav0'
  Set-Field 'fGross' '27000'
  Set-Field 'fTransit' '1500'
  Set-Field 'fDate' '2032/03/08'
  Set-Field 'fTrips' '2'
  Set-Field 'aGross' '26000'
  Set-Field 'aDate' '2032/03/06'
  (Find 'fDone').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
  (Find 'aDone').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
  Click 'nav0'
  Assert-Field 'fGross' '27000';Assert-Field 'aGross' '26000'
  Assert-Text 'reportDueGuide' '報告の目安日：2032/03/10'
  Assert-Text 'aDueGuide' '提出目安：2032/03/10まで'
  Assert-Text 'fDueGuide' '報告目安：2032/03/10'
  foreach($id in @('aPlan','fPlan')){
    $oldPlan=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$oldPlan)){throw "Editable planned date still exists: $id"}
  }
  Click 'monthNext'
  Assert-Text 'reportDueGuide' '報告の目安日：2032/04/10'
  Assert-Text 'aDueGuide' '提出目安：2032/04/10まで'
  Assert-Text 'fDueGuide' '報告目安：2032/04/10'
  Click 'monthPrev'
  Assert-Field 'fGross' '27000';Assert-Field 'aGross' '26000'
  Checkpoint 'checklist'
  Click 'reportTab1'
  $null=Find 'forecastYearFilter';$null=Find 'forecastStatusFilter';$null=Find 'editf2032-03'
  Assert-Text 'reportHead-f-plan-1' '目安日'
  Assert-Text 'reportHead-f-done-1' '報告日'
  Assert-Text 'reportCell-f-2032-04-1' '2032/04/10'
  Checkpoint 'estimate-list'
  Click 'reportTab2'
  $null=Find 'actualYearFilter';$null=Find 'actualStatusFilter';$null=Find 'edita2032-03'
  $guideCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'actualListDueGuide')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$guideCondition)){throw 'Redundant salary header guide still exists'}
  $guideTextCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'提出目安：毎月10日まで')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$guideTextCondition)){throw 'Redundant salary header text still exists'}
  Assert-Text 'reportHead-a-plan-1' '目安日'
  Assert-Text 'reportHead-a-done-1' '報告日'
  Assert-Text 'reportCell-a-2032-04-1' '2032/04/10まで'
  Assert-Text 'reportCell-a-2032-03-1' '2032/03/06'
  Checkpoint 'actual-list'
  Click 'nav0'
  Click 'save'
  if(!(Test-Path (Join-Path $data 'preview-state.json'))){throw 'No saved data'}
  Stop-App
  Start-App
  Assert-Field 'notice' '124700'
  Assert-Field 'sfGross' '24000'
  Assert-Field 'sfInsurance' '0'
  Assert-Field 'ofInsurance' '0'
  Assert-Text 'sTotal' '124,700 円'
  Click 'nav0'
  Click 'nav0'
  Assert-Field 'fGross' '27000'
  Assert-Field 'aGross' '26000'
  Checkpoint 'save-restart'
  Click 'nav2'
  $saved=Get-Content (Join-Path $data 'preview-state.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  if(@($saved.History).Count -lt 1){throw 'No saved calculation history'}
  $last=[string]$saved.History[-1].Description
  $lastPreview=$last.Substring(0,[Math]::Min(180,$last.Length)).Replace("`r`n"," ").Replace("`r"," ").Replace("`n"," ")
  if($last.Length -gt 180){$lastPreview+="…"}
  $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$lastPreview)
  if(!$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)){throw 'Saved history not displayed'}
  Checkpoint 'history'
  Stop-App
  if($script:p.ExitCode -ne 0){throw 'Application exit code was not zero'}
  Checkpoint 'clean exit'

  # Exercise the new native directory identity and window preferences on this PC.
  # Both the preference and all saved data are isolated within the disposable test root.
  $pref=Join-Path $testRoot 'storage-preference.txt'
  [IO.File]::WriteAllText($pref,$data,[Text.UTF8Encoding]::new($false))
  Start-App '2032-03' $pref
  Assert-Field 'notice' '124700'
  if(!(Test-Path ($pref+'.identity.json'))){throw 'Folder identity not registered'}
  Stop-App
  $renamed=Join-Path $testRoot 'renamed-data'
  Move-Item -LiteralPath $data -Destination $renamed
  Start-App '2032-03' $pref
  Assert-Field 'notice' '124700'
  if([IO.File]::ReadAllText($pref) -ne $renamed -or (Test-Path $data)){throw 'Renamed folder not resolved'}
  Checkpoint 'storage-rename-restart'
  $handle=[IntPtr]$script:w.Current.NativeWindowHandle
  $area=[System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
  $desiredWidth=[Math]::Min(940,$area.Width-16)
  $desiredHeight=[Math]::Min(610,$area.Height-16)
  if(![DesktopPlacement]::SetWindowPos($handle,[IntPtr]::Zero,$area.Left+8,$area.Top+8,$desiredWidth,$desiredHeight,0x0040)){throw 'Resize failed'}
  Start-Sleep -Milliseconds 400
  $beforeSize=$script:w.Current.BoundingRectangle
  Stop-App
  Start-App '2032-03' $pref $false
  $afterSize=$script:w.Current.BoundingRectangle
  if([Math]::Abs($beforeSize.Width-$afterSize.Width) -gt 3 -or [Math]::Abs($beforeSize.Height-$afterSize.Height) -gt 3){throw 'Window size not restored'}
  Assert-Field 'notice' '124700'
  Checkpoint 'window-size-restart'
  Click 'nav3'
  Assert-StoragePath $renamed $pref
  $liveRenamed=Join-Path $testRoot '変更後 保存先'
  Move-Item -LiteralPath $renamed -Destination $liveRenamed
  Assert-StoragePath $liveRenamed $pref
  if(Test-Path $renamed){throw 'Old folder recreated before saving'}
  Checkpoint 'storage-rename-idle-visible'
  Click 'nav1'
  Set-Field 'notice' '124701'
  Click 'save'
  if([IO.File]::ReadAllText($pref) -ne $liveRenamed -or (Test-Path $renamed) -or (Test-Path $data)){throw 'Live rename not followed'}
  Stop-App
  Start-App '2032-03' $pref
  Assert-Field 'notice' '124701'
  Stop-App
  if($script:p.ExitCode -ne 0){throw 'Application exit code was not zero'}
  Checkpoint 'storage-rename-live'
  $parent=Join-Path $testRoot 'parent'
  New-Item -ItemType Directory -Path $parent | Out-Null
  $moved=Join-Path $parent 'data'
  Move-Item -LiteralPath $liveRenamed -Destination $moved
  Start-App '2032-03' $pref
  Assert-Field 'notice' '124701'
  Click 'nav3'
  Assert-StoragePath $moved $pref
  Checkpoint 'storage-move-restart'
  $newParent=Join-Path $testRoot '親 フォルダー'
  Move-Item -LiteralPath $parent -Destination $newParent
  $moved=Join-Path $newParent 'data'
  Assert-StoragePath $moved $pref
  Checkpoint 'storage-parent-rename-live'
  $twice=Join-Path $newParent 'data-renamed-again'
  Move-Item -LiteralPath $moved -Destination $twice
  Assert-StoragePath $twice $pref
  Click 'nav1'
  Set-Field 'notice' '124702'
  Click 'save'
  Stop-App
  Start-App '2032-03' $pref
  Assert-Field 'notice' '124702'
  if((Test-Path $parent) -or (Test-Path $moved) -or (Test-Path $liveRenamed) -or (Test-Path $data)){throw 'Obsolete storage recreated'}
  Stop-App
  Checkpoint 'storage-repeat-rename-save-restart'

  # A separate synthetic fixture makes all six tabs long enough to scroll.
  $data=Join-Path $testRoot 'scroll-fixture'
  New-Item -ItemType Directory -Path $data | Out-Null
  $fixture=@{Schema=1;Settings=@{};Months=@{};History=@()}
  for($i=0;$i -lt 24;$i++){
    $d=([datetime]'2032-01-01').AddMonths($i)
    $fixture.Months[$d.ToString('yyyy-MM')]=@{fDate=$d.ToString('yyyy/MM/dd');fGross='27000';fDone='1';aDate=$d.ToString('yyyy/MM/dd');aGross='26000';aDone='1'}
  }
  for($i=0;$i -lt 70;$i++){$fixture.History+=@(@{Timestamp='2032-03-01 12:00:00';Month='2032-03';Description=("Synthetic history record "+$i)})}
  $fixtureFile=Join-Path $data 'preview-state.json'
  $fixture | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $fixtureFile -Encoding UTF8
  # Windows PowerShell writes a BOM; Store reads text, not raw JSON bytes.
  $fixtureHash=(Get-FileHash -LiteralPath $fixtureFile -Algorithm SHA256).Hash
  function Resize-ScrollFixture {
    $area=[System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $handle=[IntPtr]$script:w.Current.NativeWindowHandle
    if(![DesktopPlacement]::SetWindowPos($handle,[IntPtr]::Zero,$area.Left+8,$area.Top+8,[Math]::Min(940,$area.Width-16),[Math]::Min(560,$area.Height-16),0x0040)){throw 'Cannot resize scroll fixture'}
    Start-Sleep -Milliseconds 400
  }
  Start-App
  Resize-ScrollFixture
  $ids=@('nav0','reportTab1','reportTab2','nav1','nav2','nav3')
  $positions=@{}
  for($i=0;$i -lt $ids.Count;$i++){
    $id=$ids[$i]
    Click $id
    Assert-ScrollPosition 0 "$id initial"
    Set-ScrollPosition (18+12*$i)
    $positions[$id]=Scroll-Position
    if($positions[$id] -lt 1){throw "Did not scroll $id"}
  }
  foreach($id in @('nav2','nav1','reportTab2','reportTab1','nav0','nav3')){
    Click $id
    Assert-ScrollPosition $positions[$id] "$id restored"
  }
  Click 'nav3'
  Assert-ScrollPosition $positions['nav3'] 'same tab re-click'
  Checkpoint 'scroll-six-tabs-independent'
  # Exercise the real mouse wheel in both directions, not a fixed target position.
  Click 'nav2'
  Set-ScrollPosition 0
  $bounds=(Find 'pageScroll').Current.BoundingRectangle
  $handle=[IntPtr]$script:w.Current.NativeWindowHandle
  $null=[DesktopPlacement]::SetForegroundWindow($handle)
  if(![DesktopPlacement]::SetCursorPos([int]($bounds.Left+$bounds.Width/2),[int]($bounds.Top+$bounds.Height/2))){throw 'Cannot position mouse for scrolling'}
  for($wheel=0;$wheel -lt 3;$wheel++){
    [DesktopPlacement]::mouse_event(0x0800,0,0,[uint32]4294967176,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
  }
  Start-Sleep -Milliseconds 400
  $down=Scroll-Position
  if($down -le 0){throw 'Mouse wheel did not scroll down'}
  [DesktopPlacement]::mouse_event(0x0800,0,0,[uint32]120,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 400
  $up=Scroll-Position
  if($up -ge $down -or $up -le 0){throw "Mouse wheel did not scroll part way up: $down -> $up"}
  Click 'nav1'
  Assert-ScrollPosition $positions['nav1'] 'audit restored after mouse wheel'
  Click 'save'
  Assert-ScrollPosition $positions['nav1'] 'save retains position'
  Click 'nav2'
  Assert-ScrollPosition $up 'last actual mouse-wheel position restored'
  Checkpoint 'scroll-mouse-wheel-and-save'
  Click 'nav1'
  Click 'monthNext'
  Assert-ScrollPosition 0 'new month starts at top'
  Click 'monthPrev'
  Assert-ScrollPosition 0 'return to month starts at top'
  Click 'nav3'
  Assert-ScrollPosition 0 'month change clears prior positions'
  Set-ScrollPosition 75
  Click 'nav1'
  Set-ScrollPosition 60
  Stop-App
  Start-App
  Resize-ScrollFixture
  foreach($id in $ids){Click $id;Assert-ScrollPosition 0 "$id after restart"}
  Stop-App
  if((Get-FileHash -LiteralPath $fixtureFile -Algorithm SHA256).Hash -ne $fixtureHash){throw 'Scrolling modified stored data'}
  Checkpoint 'scroll-month-change-and-restart-reset'

  # Verify old history remains intact and actual input changes have before/after values.
  $data=Join-Path $testRoot 'history-change-fixture'
  New-Item -ItemType Directory -Path $data | Out-Null
  $changeFile=Join-Path $data 'preview-state.json'
  $changeFixture=@{Schema=1;Settings=@{};Months=@{'2032-03'=@{notice='124700'}};History=@(@{Timestamp='2032-03-01 12:00:00';Month='2032-03';Description='Original preserved history'})}
  $changeFixture | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $changeFile -Encoding UTF8
  Start-App
  Set-Field 'notice' '124701'
  Click 'save'
  $saved=Get-Content -LiteralPath $changeFile -Raw -Encoding UTF8 | ConvertFrom-Json
  if(@($saved.History).Count -ne 2 -or $saved.History[0].Description -cne 'Original preserved history'){throw 'Existing history was altered or unexpected records added'}
  $entry=$saved.History[-1]
  if(@($entry.Changes).Count -ne 1 -or $entry.Changes[0].Field -cne 'notice' -or $entry.Changes[0].Before -cne '124700' -or $entry.Changes[0].After -cne '124701'){throw 'Actual change details missing'}
  if([string]::IsNullOrEmpty($entry.CalculationSummary)){throw 'Calculation result not recorded'}
  Click 'save'
  Click 'nav0'
  Set-Field 'worker' '架空担当者'
  Click 'save'
  $saved=Get-Content -LiteralPath $changeFile -Raw -Encoding UTF8 | ConvertFrom-Json
  if(@($saved.History).Count -ne 3 -or $saved.History[-1].Changes[0].Field -cne 'worker' -or $saved.History[-1].CalculationSummary){throw 'Unrelated input repeated the calculation result or no-op save added history'}
  Stop-App
  Checkpoint 'history-actual-changes-no-repeat'

  # All entries deliberately belong to the same month: worst case for the history UI.
  $data=Join-Path $testRoot 'history-large-fixture'
  New-Item -ItemType Directory -Path $data | Out-Null
  $historyFile=Join-Path $data 'preview-state.json'
  $count=10000
  if($env:GITHUB_ACTIONS -eq 'true'){$count=1000000}
  $writer=[IO.StreamWriter]::new($historyFile,$false,[Text.UTF8Encoding]::new($false))
  try{
    $writer.Write('{"Schema":1,"Settings":{},"Months":{},"History":[')
    for($i=1;$i -le $count;$i++){
      if($i -gt 1){$writer.Write(',')}
      $writer.Write(('{{"Timestamp":"2032-03-01 12:00:00","Month":"2032-03","Description":"Synthetic history {0}"}}' -f $i))
    }
    $writer.Write(']}')
  }finally{$writer.Dispose()}
  $historyHash=(Get-FileHash -LiteralPath $historyFile -Algorithm SHA256).Hash
  function Assert-HistoryRecord([int]$number,[bool]$expected){
    $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,("Synthetic history "+$number))
    $found=$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
    if([bool]$found -ne $expected){throw "Unexpected history row: $number expected=$expected"}
  }
  $clock=[Diagnostics.Stopwatch]::StartNew()
  Start-App
  $startupMs=$clock.ElapsedMilliseconds
  $jsonStartupMetrics=Process-Metrics
  $clock.Restart()
  Click 'nav2'
  $firstPageMs=$clock.ElapsedMilliseconds
  $jsonHistoryMetrics=Process-Metrics
  Assert-HistoryRecord $count $true
  Assert-HistoryRecord ($count-49) $true
  Assert-HistoryRecord ($count-50) $false
  Assert-HistoryRecord 1 $false
  $clock.Restart()
  Click 'historyOlder'
  $nextPageMs=$clock.ElapsedMilliseconds
  Assert-HistoryRecord ($count-50) $true
  Assert-HistoryRecord ($count-99) $true
  Assert-HistoryRecord ($count-100) $false
  Assert-HistoryRecord $count $false
  Click 'historyNewer'
  Assert-HistoryRecord $count $true
  Click 'monthNext'
  Assert-Text 'historyPageInfo' '全0件'
  Click 'monthPrev'
  Assert-HistoryRecord $count $true
  Stop-App
  if((Get-FileHash -LiteralPath $historyFile -Algorithm SHA256).Hash -ne $historyHash){throw 'History browsing changed the stored original'}
  $reportData.historyStress=[ordered]@{entries=$count;startupMs=$startupMs;firstPageMs=$firstPageMs;nextPageMs=$nextPageMs;maxDisplayedRows=50}
  Write-Host ("History stress: "+($reportData.historyStress | ConvertTo-Json -Compress))
  Checkpoint 'history-large-bounded-display'

  # Compare save I/O on a disposable copy of the identical JSON fixture.
  $originalFixtureDir=$data
  $data=Join-Path $testRoot 'json-save-benchmark'
  New-Item -ItemType Directory -Path $data | Out-Null
  $benchmarkJson=Join-Path $data 'preview-state.json'
  Copy-Item -LiteralPath $historyFile -Destination $benchmarkJson
  Start-App
  $beforeJsonSave=Process-Metrics
  $clock.Restart()
  Set-Field 'notice' '124702'
  Click 'save'
  Wait-SaveComplete
  $jsonSaveMs=$clock.ElapsedMilliseconds
  $afterJsonSave=Process-Metrics
  $jsonSaveIo=[ordered]@{elapsedMs=$jsonSaveMs;readBytes=($afterJsonSave.readBytes-$beforeJsonSave.readBytes);writeBytes=($afterJsonSave.writeBytes-$beforeJsonSave.writeBytes);writeOps=($afterJsonSave.writeOps-$beforeJsonSave.writeOps);cpuMs=($afterJsonSave.cpuMs-$beforeJsonSave.cpuMs)}
  Stop-App
  Start-App
  Assert-Field 'notice' '124702'
  Stop-App
  if((Get-FileHash -LiteralPath $historyFile -Algorithm SHA256).Hash -ne $historyHash){throw 'JSON benchmark altered migration source'}
  $data=$originalFixtureDir

  # Explicit migration to a separate disposable directory. Never touch real user data.
  $source=$data
  $candidate=Join-Path $testRoot 'sqlite-candidate'
  $migration=Start-Process $Exe -ArgumentList @('--create-sqlite-candidate',('"{0}"' -f $source),'--data-dir',('"{0}"' -f $candidate)) -PassThru
  if(!$migration.WaitForExit(120000)){$migration.Kill();throw 'SQLite candidate migration timeout'}
  if($migration.ExitCode -ne 0){throw 'SQLite migration failed'}
  $db=Join-Path $candidate 'welfare-state.sqlite3'
  $archived=Join-Path $candidate 'MigrationOriginals/preview-state.json'
  if(!(Test-Path -LiteralPath $db) -or (Test-Path (Join-Path $candidate 'preview-state.json'))){throw 'Candidate layout incorrect'}
  foreach($path in @($historyFile,$archived)){
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $historyHash){throw 'Migration original changed'}
  }
  $data=$candidate
  $dbPref=Join-Path $testRoot 'sqlite-location.txt'
  [IO.File]::WriteAllText($dbPref,$candidate)
  $clock.Restart()
  Start-App '2032-03' $dbPref
  $dbStartupMs=$clock.ElapsedMilliseconds
  $dbStartupMetrics=Process-Metrics
  $clock.Restart()
  Click 'nav2'
  $dbPageMs=$clock.ElapsedMilliseconds
  $dbHistoryMetrics=Process-Metrics
  Assert-HistoryRecord $count $true
  Assert-HistoryRecord ($count-50) $false
  Click 'historyOlder'
  Assert-HistoryRecord ($count-50) $true
  Click 'historyNewer'
  Click 'nav1'
  $beforeDbSave=Process-Metrics
  $clock.Restart()
  Set-Field 'notice' '124702'
  Click 'save'
  Wait-SaveComplete
  $dbSaveMs=$clock.ElapsedMilliseconds
  $afterDbSave=Process-Metrics
  $dbSaveIo=[ordered]@{readBytes=($afterDbSave.readBytes-$beforeDbSave.readBytes);writeBytes=($afterDbSave.writeBytes-$beforeDbSave.writeBytes);writeOps=($afterDbSave.writeOps-$beforeDbSave.writeOps);cpuMs=($afterDbSave.cpuMs-$beforeDbSave.cpuMs)}
  $reportData.historyResources=[ordered]@{entries=$count;jsonStartup=$jsonStartupMetrics;jsonHistory=$jsonHistoryMetrics;sqliteStartup=$dbStartupMetrics;sqliteHistory=$dbHistoryMetrics;jsonSaveDelta=$jsonSaveIo;sqliteSaveDelta=$dbSaveIo}
  Write-Host ("History resource counters: "+($reportData.historyResources | ConvertTo-Json -Depth 5 -Compress))
  Stop-App
  Start-App '2032-03' $dbPref
  Assert-Field 'notice' '124702'
  Click 'nav2'
  $info=(Find 'historyPageInfo').Current.Name
  $expectedCount=($count+1).ToString('N0')
  if(!$info.StartsWith("全"+$expectedCount+"件")){throw "Unexpected persisted SQLite history count: $info"}
  Assert-HistoryRecord $count $true
  Click 'nav3'
  $renamed=Join-Path $testRoot 'SQLite 名称変更'
  Move-Item -LiteralPath $candidate -Destination $renamed
  Assert-StoragePath $renamed $dbPref
  Click 'nav1'
  Set-Field 'notice' '124703'
  Click 'save'
  Stop-App
  Start-App '2032-03' $dbPref
  Assert-Field 'notice' '124703'
  Stop-App
  if(Test-Path -LiteralPath $candidate){throw 'Old SQLite directory recreated'}
  foreach($path in @($historyFile,(Join-Path $renamed 'MigrationOriginals/preview-state.json'))){
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $historyHash){throw 'Original changed after SQLite editing'}
  }
  $reportData.sqliteIntegration=[ordered]@{entries=$count;startupMs=$dbStartupMs;firstPageMs=$dbPageMs;saveActionMs=$dbSaveMs}
  Write-Host ("SQLite desktop integration: "+($reportData.sqliteIntegration | ConvertTo-Json -Compress))
  Checkpoint 'sqlite-candidate-ui-save-rename'

  $liveDb=Join-Path $renamed 'welfare-state.sqlite3'
  $liveDbHash=(Get-FileHash -LiteralPath $liveDb -Algorithm SHA256).Hash
  $restoredDir=Join-Path $testRoot 'sqlite-restored'
  $restore=Start-Process $Exe -ArgumentList @('--restore-backup',('"{0}"' -f $renamed),'--data-dir',('"{0}"' -f $restoredDir)) -PassThru
  if(!$restore.WaitForExit(120000)){$restore.Kill();throw 'SQLite restore timeout'}
  if($restore.ExitCode -ne 0){throw 'SQLite restore failed'}
  $archive=@(Get-ChildItem (Join-Path $restoredDir 'RecoveryOriginals') -Recurse -File -Filter 'previous-current.sqlite3')
  if($archive.Count -ne 1){throw 'Full pre-restore database archive missing'}
  $data=$restoredDir
  Start-App
  Assert-Field 'notice' '124702'
  Click 'nav2'
  $info=(Find 'historyPageInfo').Current.Name
  if(!$info.StartsWith("全"+($count+1).ToString('N0')+"件")){throw "Restored history cutoff incorrect: $info"}
  Assert-HistoryRecord $count $true
  Stop-App
  # Check the archive itself by opening only an isolated COPY as an ordinary store.
  $data=Join-Path $testRoot 'archive-verification'
  New-Item -ItemType Directory -Path $data | Out-Null
  Copy-Item -LiteralPath $archive[0].FullName -Destination (Join-Path $data 'welfare-state.sqlite3')
  Start-App
  Assert-Field 'notice' '124703'
  Click 'nav2'
  $info=(Find 'historyPageInfo').Current.Name
  if(!$info.StartsWith("全"+($count+2).ToString('N0')+"件")){throw "Archived history incomplete: $info"}
  Stop-App
  if((Get-FileHash -LiteralPath $liveDb -Algorithm SHA256).Hash -ne $liveDbHash){throw 'Restore modified original live database'}
  if((Get-FileHash -LiteralPath (Join-Path $restoredDir 'MigrationOriginals/preview-state.json') -Algorithm SHA256).Hash -ne $historyHash){throw 'Restore lost original JSON'}
  Checkpoint 'sqlite-restore-previous-with-full-archive'

  # A real focused textbox, with pauses longer than the existing autosave interval.
  # Use an isolated SQLite candidate so ordinary user data is never touched.
  $groupSource=Join-Path $testRoot 'edit-group-source'
  New-Item -ItemType Directory -Path $groupSource | Out-Null
  $groupSeed=Join-Path $groupSource 'preview-state.json'
  [IO.File]::WriteAllText($groupSeed,'{"Schema":1,"Settings":{},"Months":{"2032-03":{"notice":"10000"}},"History":[]}')
  $data=Join-Path $testRoot 'edit-group-db'
  $migration=Start-Process $Exe -ArgumentList @('--create-sqlite-candidate',('"{0}"' -f $groupSource),'--data-dir',('"{0}"' -f $data)) -PassThru
  if(!$migration.WaitForExit(120000)){$migration.Kill();throw 'Edit group migration timeout'}
  if($migration.ExitCode -ne 0){throw 'Edit group migration failed'}
  Start-App
  (Find 'notice').SetFocus()
  Start-Sleep -Milliseconds 200
  foreach($value in @('20000','30000','40000')){
    Set-Field 'notice' $value
    Start-Sleep -Milliseconds 1100
  }
  Click 'nav2'
  if(!(Find 'historyPageInfo').Current.Name.StartsWith('全1件')){throw 'Paused edits did not group into one history record'}
  $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'役所側：総支給額')
  # Inspect the actual rendered history text for original/final values.
  $descCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Text)
  $texts=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$descCondition) | ForEach-Object {$_.Current.Name})
  if(!($texts | Where-Object {$_ -like '*10000 → 40000*'})){throw 'Grouped history lost original or final value'}
  Click 'nav1'
  (Find 'notice').SetFocus()
  Set-Field 'notice' '50000'
  Start-Sleep -Milliseconds 1100
  Set-Field 'notice' '40000'
  Start-Sleep -Milliseconds 1100
  Click 'nav2'
  if(!(Find 'historyPageInfo').Current.Name.StartsWith('全1件')){throw 'Reverted edit created an unnecessary record'}
  Click 'nav1'
  (Find 'notice').SetFocus()
  Set-Field 'notice' '60000'
  Start-Sleep -Milliseconds 1100
  # Simulate a crash AFTER autosave, before the input loses focus.
  Stop-Process -Id $script:p.Id -Force
  $script:p.WaitForExit()
  Start-App
  Assert-Field 'notice' '60000'
  Click 'nav2'
  if(!(Find 'historyPageInfo').Current.Name.StartsWith('全2件')){throw 'Autosaved provisional history was lost or duplicated after restart'}
  $texts=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$descCondition) | ForEach-Object {$_.Current.Name})
  if(!($texts | Where-Object {$_ -like '*40000 → 60000*'})){throw 'Recovered history lost original/final values'}
  Stop-App
  Start-App
  Click 'nav2'
  if(!(Find 'historyPageInfo').Current.Name.StartsWith('全2件')){throw 'Restart duplicated recovered history'}
  Stop-App
  Checkpoint 'sqlite-grouped-autosave-and-crash-recovery'

  # Reproduce the reported failure: old imported records contain long multi-line
  # calculation dumps, rather than the tiny one-line records used previously.
  $legacySource=Join-Path $testRoot 'long-record-source'
  New-Item -ItemType Directory -Path $legacySource | Out-Null
  $legacyJson=Join-Path $legacySource 'preview-state.json'
  $line="最低生活費（冬季込） 自分=103210 役所=未入力 差額=―`r`n"
  $longBody=("長文先頭`r`n"+($line*2000)+"長文末尾")
  $hugeBody=("原本先頭`r`n"+($line*30000)+"原本末尾")
  $legacyRows=@()
  for($i=1;$i -le 54;$i++){$legacyRows+=@(@{Timestamp='旧版履歴（記録日時不明）';Month='2032-03';Description=$longBody})}
  $legacyRows+=@(@{Timestamp='旧版 2032-03-01 12:00:00 UTC';Month='2032-03';Description=$hugeBody})
  @{Schema=1;Settings=@{};Months=@{};History=$legacyRows} | ConvertTo-Json -Depth 6 -Compress | Set-Content -LiteralPath $legacyJson -Encoding UTF8
  $sourceHash=(Get-FileHash -LiteralPath $legacyJson -Algorithm SHA256).Hash
  $data=Join-Path $testRoot 'long-record-db'
  $migration=Start-Process $Exe -ArgumentList @('--create-sqlite-candidate',('"{0}"' -f $legacySource),'--data-dir',('"{0}"' -f $data)) -PassThru
  if(!$migration.WaitForExit(120000)){$migration.Kill();throw 'Long history migration timeout'}
  if($migration.ExitCode -ne 0){throw 'Long history migration failed'}
  $longDb=Join-Path $data 'welfare-state.sqlite3'
  $longHash=(Get-FileHash -LiteralPath $longDb -Algorithm SHA256).Hash
  Start-App
  $clock.Restart()
  Click 'nav2'
  $null=Find 'historyPageInfo'
  $null=Find 'historyDetail55'
  $longPageMs=$clock.ElapsedMilliseconds
  if($longPageMs -gt 2000){throw "Long history page exceeds 2 seconds: $longPageMs ms"}
  $names=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$descCondition) | ForEach-Object {$_.Current.Name})
  if($names | Where-Object {$_.Length -gt 181}){throw 'Unbounded text exposed in history list'}
  if($names | Where-Object {$_ -like '*原本末尾*' -or $_ -like '*長文末尾*'}){throw 'Long record body was rendered inline'}
  if(!($names | Where-Object {$_ -like '原本先頭*'})){throw 'Long record preview missing'}
  $detailCondition=[System.Windows.Automation.AndCondition]::new(
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'詳細'),
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
  $details=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$detailCondition))
  if($details.Count -ne 50){throw "Expected 50 compact detail controls, got $($details.Count)"}
  $first=(Find 'historyDetail55').Current.BoundingRectangle
  $second=(Find 'historyDetail54').Current.BoundingRectangle
  if(($second.Top-$first.Top) -gt 85 -or ($second.Top-$first.Top) -le 0){throw 'Record heights are unbounded'}
  $scrollClock=[Diagnostics.Stopwatch]::StartNew()
  foreach($percent in @(25,50,75,100,50,0)){
    Set-ScrollPosition $percent
    Assert-ScrollPosition $percent "long history scroll"
  }
  $scrollMs=$scrollClock.ElapsedMilliseconds
  if($scrollMs -gt 6000){throw "Long history scroll test exceeds 6 seconds: $scrollMs ms"}
  $clock.Restart()
  Click 'nav1'
  Click 'nav2'
  $null=Find 'historyDetail55'
  $returnMs=$clock.ElapsedMilliseconds
  if($returnMs -gt 3000){throw "Long history tab round trip exceeds 3 seconds: $returnMs ms"}
  Click 'historyDetail55'
  $main=$script:w
  $dialogCondition=[System.Windows.Automation.AndCondition]::new(
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'履歴の詳細'),
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,[int]$script:p.Id))
  $dialog=$null
  for($i=0;$i -lt 30 -and !$dialog;$i++){
    $dialog=$root.FindFirst([System.Windows.Automation.TreeScope]::Children,$dialogCondition)
    if(!$dialog){$dialog=$main.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$dialogCondition)}
    if(!$dialog){Start-Sleep -Milliseconds 150}
  }
  if(!$dialog){throw 'History detail dialog did not open'}
  $script:w=$dialog
  # WPF TextBox normalizes line breaks; compare normalized content.
  function Normalize-HistoryText([string]$value){return $value.Replace("`r`n","`n").Replace("`r","`n")}
  $actual=(Find 'historyDetailText').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
  if((Normalize-HistoryText $actual) -cne (Normalize-HistoryText $hugeBody.Substring(0,2000))){throw 'First detail chunk differs from original'}
  Click 'historyDetailNext'
  $actual=(Find 'historyDetailText').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
  if((Normalize-HistoryText $actual) -cne (Normalize-HistoryText $hugeBody.Substring(2000,2000))){throw 'Next detail chunk differs from original'}
  Click 'historyDetailClose'
  $script:w=$main
  $clock.Restart()
  Click 'historyOlder'
  $null=Find 'historyDetail5'
  $olderMs=$clock.ElapsedMilliseconds
  if($olderMs -gt 2000){throw "Older long history page exceeds 2 seconds: $olderMs ms"}
  $names=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$descCondition) | ForEach-Object {$_.Current.Name})
  if($names | Where-Object {$_.Length -gt 181}){throw 'Second page contains unbounded text'}
  Stop-App
  if((Get-FileHash -LiteralPath $longDb -Algorithm SHA256).Hash -ne $longHash){throw 'Reading details modified DB'}
  if((Get-FileHash -LiteralPath $legacyJson -Algorithm SHA256).Hash -ne $sourceHash){throw 'Reading details modified original'}
  $reportData.longHistory=[ordered]@{records=55;longestChars=$hugeBody.Length;firstPageMs=$longPageMs;scrollSequenceMs=$scrollMs;tabRoundTripMs=$returnMs;olderPageMs=$olderMs;maxPreviewChars=180;detailChunkChars=2000}
  Write-Host ("Long history UI: "+($reportData.longHistory | ConvertTo-Json -Compress))
  Checkpoint 'long-legacy-history-compact-and-original-preserved'
  $reportData.result='PASS'
}catch{
  $reportData.error=[ordered]@{stage=$stage;message=($_.Exception.Message.Replace([string]$env:USERPROFILE,'<USERPROFILE>'));type=$_.Exception.GetType().FullName}
  Write-Host "FAIL: $stage"
}finally{
  if($script:p -and !$script:p.HasExited){try{Stop-Process -Id $script:p.Id -Force -ErrorAction Stop}catch{}}
  if($testRoot -and (Test-Path -LiteralPath $testRoot)){try{Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction Stop}catch{}}
  $reportData.durationMs=$watch.ElapsedMilliseconds
  $reportData | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Report -Encoding UTF8
}
if($reportData.result -ne 'PASS'){exit 1}
exit 0
