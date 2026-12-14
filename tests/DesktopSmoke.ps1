param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DesktopPlacement {
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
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
$data=Join-Path $env:RUNNER_TEMP ('welfare-synthetic-'+[Guid]::NewGuid())
New-Item -ItemType Directory -Force artifacts | Out-Null
$script:p=$null; $script:w=$null
function Start-App([string]$Month='2032-03',[string]$Preference='',[bool]$Resize=$true,[bool]$Normal=$false) {
  $arguments=@('--month',$Month)
  if(!$Normal){$arguments+=@('--data-dir',('"{0}"' -f $data));if($Preference){$arguments+=@('--storage-preference',('"{0}"' -f $Preference))}}
  $script:p=Start-Process $Exe -ArgumentList $arguments -PassThru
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
function Mouse-ClickAt([int]$x,[int]$y){
  if(![DesktopPlacement]::SetCursorPos($x,$y)){throw 'Cannot position mouse'}
  [DesktopPlacement]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  [DesktopPlacement]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 300
}
function Move-CursorAway {
  $r=$script:w.Current.BoundingRectangle
  $null=[DesktopPlacement]::SetCursorPos([int]($r.Right-5),[int]($r.Top+5))
  Start-Sleep -Milliseconds 250
}
# Exercise the actual native hover lifetime rather than forcing IsOpen.
function Find-HoverTip {
  $processCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,[int]$script:p.Id)
  $tipCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::ToolTip)
  foreach($surface in $root.FindAll([System.Windows.Automation.TreeScope]::Children,$processCondition)){
    if($surface.Current.ControlType -eq [System.Windows.Automation.ControlType]::ToolTip -and !$surface.Current.IsOffscreen){return $surface}
    $tip=$surface.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$tipCondition)
    if($tip -and !$tip.Current.IsOffscreen){return $tip}
  }
  return $null
}
function Capture-HoverTip([string]$id,[string]$expected,[string]$name){
  Move-CursorAway
  $r=(Find $id).Current.BoundingRectangle
  if($r.IsEmpty -or (Find $id).Current.IsOffscreen){throw "Hover target not visible: $id"}
  $null=[DesktopPlacement]::SetCursorPos([int]($r.Left+$r.Width/2),[int]($r.Top+$r.Height/2))
  $tip=$null
  for($i=0;$i -lt 24;$i++){
    $tip=Find-HoverTip
    if($tip){break}
    Start-Sleep -Milliseconds 100
  }
  if(!$tip){throw "Tooltip did not open: $id"}
  $textCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$expected)
  if($tip.Current.Name -ne $expected -and !$tip.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$textCondition)){throw "Tooltip content mismatch: $id"}
  Capture $name
  Move-CursorAway
  for($i=0;$i -lt 15;$i++){
    if(!(Find-HoverTip)){Write-Host "PASS: real hover, tooltip content and dismissal: $id";return}
    Start-Sleep -Milliseconds 100
  }
  throw "Tooltip did not close after moving away: $id"
}
function Read-ScreenPixel([int]$x,[int]$y){
  $bmp=New-Object Drawing.Bitmap(1,1)
  $g=[Drawing.Graphics]::FromImage($bmp)
  try{$g.CopyFromScreen($x,$y,0,0,$bmp.Size);return $bmp.GetPixel(0,0)}
  finally{$g.Dispose();$bmp.Dispose()}
}
function Assert-NavFill([string]$id,[int]$expected){
  $r=(Find $id).Current.BoundingRectangle
  $p=Read-ScreenPixel ([int]($r.Left+5)) ([int]($r.Top+$r.Height/2))
  if([Math]::Abs([int]$p.R-$expected) -gt 4 -or [Math]::Abs([int]$p.G-$expected) -gt 4 -or [Math]::Abs([int]$p.B-$expected) -gt 4){throw "Navigation fill mismatch: $id $p expected $expected"}
}
function Assert-PeriodOutline([string]$id){
  # Inspect just the top/bottom border and adjacent margin, not the text.
  # Date changes can shift fractional layout coordinates and text antialiasing.
  $r=(Find $id).Current.BoundingRectangle
  $left=[int][Math]::Ceiling($r.Left+$r.Width*0.25)
  $right=[int][Math]::Floor($r.Right-$r.Width*0.25)
  $top=[int][Math]::Floor($r.Top)-3
  $bottom=[int][Math]::Ceiling($r.Bottom)+3
  $width=$right-$left+1
  $height=$bottom-$top+1
  $bmp=New-Object Drawing.Bitmap($width,$height)
  $g=[Drawing.Graphics]::FromImage($bmp)
  try{
    $g.CopyFromScreen($left,$top,0,0,$bmp.Size)
    for($y=0;$y -lt $height;$y++){
      if($y -gt 4 -and $y -lt ($height-5)){continue}
      for($x=0;$x -lt $width;$x++){
        $p=$bmp.GetPixel($x,$y)
        if($p.R -lt 180 -or $p.G -lt 180 -or $p.B -lt 180){throw "Unexpected dark focus outline: $id pixel $x,$y $p"}
      }
    }
  }finally{$g.Dispose();$bmp.Dispose()}
}
function Assert-VisibleStoragePath([string]$expected,[string]$pref){
  $scroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,100)}
  $deadline=[DateTime]::UtcNow.AddSeconds(15)
  do {
    $element=Find 'storagePath'
    $shown=$element.Current.Name
    if(!$element.Current.IsOffscreen -and $shown -ceq $expected -and [IO.File]::ReadAllText($pref) -ceq $expected){return}
    Start-Sleep -Milliseconds 250
  }while([DateTime]::UtcNow -lt $deadline)
  throw "Settings path not refreshed without save: $shown"
}
function Wait-Dialog([string]$name){
  $c=[System.Windows.Automation.AndCondition]::new(
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,[int]$script:p.Id),
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name))
  for($i=0;$i -lt 40;$i++){
    $d=$root.FindFirst([System.Windows.Automation.TreeScope]::Children,$c)
    if(!$d){$d=$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$c)}
    if($d){return $d}
    Start-Sleep -Milliseconds 200
  }
  $foreground=[DesktopPlacement]::GetForegroundWindow()
  if($foreground -ne [IntPtr]::Zero){Write-Host ([DesktopPlacement]::DescribeChildren($foreground))}
  throw "Dialog not found: $name"
}
function Focus-Dialog($dialog){
  $handle=[IntPtr]$dialog.Current.NativeWindowHandle
  $null=[DesktopPlacement]::SetForegroundWindow($handle)
  Start-Sleep -Milliseconds 300
  if([DesktopPlacement]::GetForegroundWindow() -ne $handle){throw "Dialog not in foreground: $($dialog.Current.Name)"}
}
function Dialog-Button($dialog,[string]$id){
  Focus-Dialog $dialog
  $handle=[IntPtr]$dialog.Current.NativeWindowHandle
  # Use the native child HWND rather than a duplicate or absent UIA ID.
  for($i=0;$i -lt 20;$i++){
    $child=[DesktopPlacement]::FindButton($handle,[int]$id)
    if($child -ne [IntPtr]::Zero -and [DesktopPlacement]::IsWindowVisible($child) -and [DesktopPlacement]::IsWindowEnabled($child)){
      $button=[System.Windows.Automation.AutomationElement]::FromHandle($child)
      $r=$button.Current.BoundingRectangle
      if(!$r.IsEmpty -and $r.Width -gt 0 -and $r.Height -gt 0){
        Write-Host "Native dialog button: $($button.Current.Name) id=$id"
        $null=[DesktopPlacement]::SetCursorPos([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
        [DesktopPlacement]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
        [DesktopPlacement]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
        Start-Sleep -Milliseconds 500
        return
      }
    }
    Start-Sleep -Milliseconds 200
  }
  Write-Host ([DesktopPlacement]::DescribeChildren($handle))
  throw "Native dialog button unavailable: $id"
}
function Choose-NativeFolder([string]$title,[string]$path){
  $dialog=Wait-Dialog $title
  Focus-Dialog $dialog
  # Navigate to the requested folder using the address bar, then explicitly
  # press the native Select Folder button. Enter alone only navigates.
  [System.Windows.Forms.SendKeys]::SendWait('%d')
  [System.Windows.Forms.Clipboard]::SetText($path)
  [System.Windows.Forms.SendKeys]::SendWait('^v')
  [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
  Start-Sleep -Milliseconds 800
  $dialog=Wait-Dialog $title
  Write-Host "Folder navigation completed; confirming native selection"
  Dialog-Button $dialog '1'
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
function Capture([string]$name){
  Start-Sleep -Milliseconds 400
  $r=$script:w.Current.BoundingRectangle
  $screen=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  if($r.Left -lt $screen.Left -or $r.Top -lt $screen.Top -or $r.Right -gt $screen.Right -or $r.Bottom -gt $screen.Bottom){throw "Window outside capture display: $r / $screen"}
  $bmp=New-Object Drawing.Bitmap([int]$r.Width,[int]$r.Height)
  $g=[Drawing.Graphics]::FromImage($bmp)
  try{
    $g.CopyFromScreen([int]$r.X,[int]$r.Y,0,0,$bmp.Size)
    $bmp.Save((Join-Path $PWD "artifacts/$name.png"),[Drawing.Imaging.ImageFormat]::Png)
    $colors=New-Object 'System.Collections.Generic.HashSet[int]'
    for($y=0;$y -lt $bmp.Height;$y+=8){for($x=0;$x -lt $bmp.Width;$x+=8){$null=$colors.Add($bmp.GetPixel($x,$y).ToArgb())}}
    if($colors.Count -lt 8){throw "Blank screenshot: $name"}
    Write-Host "Captured $name ($($colors.Count) sampled colors)"
  }finally{$g.Dispose();$bmp.Dispose()}
}
function Stop-App {
  $script:p.Refresh()
  if(!$script:p.HasExited){
    if(!$script:p.CloseMainWindow()){throw 'Could not close application'}
    if(!$script:p.WaitForExit(15000)){throw 'Application failed to close cleanly'}
  }
}
try{
  # Isolated synthetic visual fixture matching the confirmed reference's sample rows.
  # No user data is used; the ordinary calculation regression fixture remains separate.
  $regularData=$data
  $data=Join-Path $env:RUNNER_TEMP ('welfare-forecast-reference-'+[Guid]::NewGuid())
  New-Item -ItemType Directory $data | Out-Null
  $fixture=@{Schema=1;Settings=@{worker='サンプル担当者'};Months=@{};History=@()}
  foreach($row in @(
    @('2026-09','2026/09/09','50000'),
    @('2026-10','2026/10/01','40000'),
    @('2026-11','2026/11/09','40000'),
    @('2026-12','2026/12/08','45000')
  )){
    $fixture.Months[$row[0]]=@{fDate=$row[1];fGross=$row[2];fDone='1';fTrips='1';fTransit='1940';fWorker='サンプル担当者'}
  }
  $fixture.Months['2027-01']=@{fPlan='2027/01/23';fTrips='1';fTransit='1940';fWorker='サンプル担当者'}
  foreach($key in @('2026-09','2026-10','2026-11','2026-12','2027-01')){
    $record=$fixture.Months[$key]
    $record.aTrips='1';$record.aTransit='1940';$record.aWorker='サンプル担当者'
    if($record.fDone -eq '1'){
      $record.aDone='1';$record.aDate=$record.fDate;$record.aGross=$record.fGross;$record.aInsurance='206'
    }else{$record.aPlan=$record.fPlan}
  }
  [IO.File]::WriteAllText((Join-Path $data 'preview-state.json'),($fixture|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
  Start-App '2026-12'
  Click 'reportTab1'
  $null=Find 'forecastYearFilter'
  $null=Find 'forecastStatusFilter'
  $monthCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'monthPrev')
  $oldNavigation=$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$monthCondition)
  if($oldNavigation -and !$oldNavigation.Current.IsOffscreen){throw 'Confirmed forecast reference must not show month navigation'}
  Capture 'forecast-reference'
  Capture-HoverTip 'reportHead-f-done-5' '保護費反映月' 'tooltip-forecast-header'
  # Use actual mouse drags at the same narrow window width as the reported issue.
  $window=(Find 'reportHead-f-plan-3').Current.BoundingRectangle
  $handle=[IntPtr]$script:w.Current.NativeWindowHandle
  $area=[System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
  $originalWindow=$script:w.Current.BoundingRectangle
  if(![DesktopPlacement]::SetWindowPos($handle,[IntPtr]::Zero,$area.Left+8,$area.Top+8,900,620,0x0040)){throw 'Narrow report resize failed'}
  Start-Sleep -Milliseconds 400
  function Drag-ReportBoundary([string]$prefix,[string]$group,[int]$index,[int]$distance){
    $id="reportResize-$prefix-$group-$index"
    $r=(Find $id).Current.BoundingRectangle
    $x=[int]($r.Left+$r.Width/2);$y=[int]($r.Top+$r.Height/2)
    $null=[DesktopPlacement]::SetCursorPos($x,$y)
    Start-Sleep -Milliseconds 100
    [DesktopPlacement]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    try{
      for($j=1;$j -le 8;$j++){
        $null=[DesktopPlacement]::SetCursorPos([int]($x+$distance*$j/8),$y)
        Start-Sleep -Milliseconds 45
      }
    }finally{[DesktopPlacement]::mouse_event(4,0,0,0,[UIntPtr]::Zero)}
    Start-Sleep -Milliseconds 250
  }
  function Assert-ReportDrag([string]$prefix,[int]$index,[string]$group='plan'){
    $leftId="reportHead-$prefix-$group-$index";$rightId="reportHead-$prefix-$group-"+($index+1)
    $other=if($group -eq 'plan'){'done'}else{'plan'}
    $l=(Find $leftId).Current.BoundingRectangle
    $r=(Find $rightId).Current.BoundingRectangle
    $cell=(Find "reportCell-$prefix-2026-12-$index").Current.BoundingRectangle
    Drag-ReportBoundary $prefix $group $index 25
    $l2=(Find $leftId).Current.BoundingRectangle
    $r2=(Find $rightId).Current.BoundingRectangle
    $cell2=(Find "reportCell-$prefix-2026-12-$index").Current.BoundingRectangle
    if($l2.Width-$l.Width -lt 10 -or $r.Width-$r2.Width -lt 10){throw 'Mouse drag did not redistribute adjacent column widths'}
    if([Math]::Abs(($l2.Width-$l.Width)-($r.Width-$r2.Width)) -gt 3){throw 'Combined column width changed'}
    if([Math]::Abs($cell2.Width-$cell.Width-($l2.Width-$l.Width)) -gt 3){throw 'Data row width did not follow header'}
    $otherRect=(Find "reportHead-$prefix-$other-$index").Current.BoundingRectangle
    if([Math]::Abs($otherRect.Width-$l2.Width) -gt 3){throw 'Report group header widths diverged'}
    return $l2.Width
  }
  function Assert-ReportRowSpacing([string]$prefix){
    $a=(Find "reportCell-$prefix-2026-12-1").Current.BoundingRectangle
    $b=(Find "reportCell-$prefix-2026-11-1").Current.BoundingRectangle
    $c=(Find "reportCell-$prefix-2026-10-1").Current.BoundingRectangle
    $pitch=($b.Top+$b.Height/2)-($a.Top+$a.Height/2)
    $pitch2=($c.Top+$c.Height/2)-($b.Top+$b.Height/2)
    if($pitch -lt 30 -or [Math]::Abs($pitch-$pitch2) -gt 2){throw "Report row spacing insufficient or uneven: $prefix $pitch $pitch2"}
    $amount=(Find "reportCell-$prefix-2026-12-4").Current.BoundingRectangle
    if([Math]::Abs(($amount.Top+$amount.Height/2)-($a.Top+$a.Height/2)) -gt 2){throw "Report row contents are not vertically centered: $prefix"}
    Write-Host "PASS: report row spacing $prefix pitch=$pitch"
  }
  function Assert-ReportHeaderSpacing([string]$prefix){
    $title=(Find 'reportListTitle').Current.BoundingRectangle
    $desc=(Find 'reportListDescription').Current.BoundingRectangle
    $worker=(Find 'reportListWorker').Current.BoundingRectangle
    $planned=(Find "reportSection-$prefix-plan").Current.BoundingRectangle
    $done=(Find "reportSection-$prefix-done").Current.BoundingRectangle
    $column=(Find "reportHead-$prefix-plan-1").Current.BoundingRectangle
    $planRow=(Find "reportCell-$prefix-2027-01-1").Current.BoundingRectangle
    if($desc.Top-$title.Bottom -lt 9 -or $worker.Top-$desc.Bottom -lt 24 -or
       $planned.Top-$worker.Bottom -lt 24 -or $column.Top-$planned.Bottom -lt 10 -or
       $done.Top-$planRow.Bottom -lt 28){throw "Report header or section spacing is insufficient: $prefix"}
    Write-Host "PASS: report header spacing $prefix"
  }
  Assert-ReportRowSpacing 'f'
  Assert-ReportHeaderSpacing 'f'
  Assert-Text 'reportHead-f-plan-1' '目安日'
  Assert-Text 'reportHead-f-done-1' '報告日'
  Assert-Text 'reportCell-f-2027-01-1' '2027/01/10'
  Assert-Text 'reportCell-f-2026-12-1' '2026/12/08'
  Capture 'forecast-narrow-before-resize'
  $savedWidth=Assert-ReportDrag 'f' 3
  $null=Assert-ReportDrag 'f' 5 'done'
  Capture 'forecast-narrow-after-resize'
  Click 'nav0'
  if($script:w.Current.Name -like '*試作版*'){throw 'Prototype title is still visible'}
  $prototype=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'試作版・限定基準／旧版の保存先は変更しません')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$prototype)){throw 'Prototype banner is still visible'}
  Assert-Text 'reportDueGuide' '報告の目安日：2026/12/10'
  Assert-Text 'aDueGuide' '提出目安：2026/12/10まで'
  Assert-Text 'fDueGuide' '報告目安：2026/12/10'
  foreach($id in @('aPlan','fPlan')){
    $oldPlan=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$oldPlan)){throw "Editable planned date still exists: $id"}
  }
  Capture 'tasks-report-due-december'
  Click 'monthNext'
  Assert-Text 'reportDueGuide' '報告の目安日：2027/01/10'
  Assert-Text 'aDueGuide' '提出目安：2027/01/10まで'
  Assert-Text 'fDueGuide' '報告目安：2027/01/10'
  foreach($id in @('aPlan','fPlan')){
    $oldPlan=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$oldPlan)){throw "Editable planned date still exists: $id"}
  }
  Click 'monthPrev'
  Click 'reportTab1'
  if([Math]::Abs((Find 'reportHead-f-plan-3').Current.BoundingRectangle.Width-$savedWidth) -gt 3){throw 'Column width lost after tab switch'}
  Click 'reportTab2'
  $guideCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'actualListDueGuide')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$guideCondition)){throw 'Redundant salary header guide still exists'}
  $guideTextCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'提出目安：毎月10日まで')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$guideTextCondition)){throw 'Redundant salary header text still exists'}
  $null=Assert-ReportDrag 'a' 3
  $null=Assert-ReportDrag 'a' 5 'done'
  Assert-ReportRowSpacing 'a'
  Assert-ReportHeaderSpacing 'a'
  Assert-Text 'reportHead-a-plan-1' '目安日'
  Assert-Text 'reportHead-a-done-1' '報告日'
  Assert-Text 'reportCell-a-2027-01-1' '2027/01/10まで'
  Assert-Text 'reportCell-a-2026-12-1' '2026/12/08'
  Capture 'salary-narrow-after-resize'
  Click 'reportTab1'
  $guideCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'actualListDueGuide')
  if($script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$guideCondition)){throw 'Salary guide leaked into forecast list'}
  if([Math]::Abs((Find 'reportHead-f-plan-3').Current.BoundingRectangle.Width-$savedWidth) -gt 3){throw 'Salary resize changed forecast column layout'}
  if(![DesktopPlacement]::SetWindowPos($handle,[IntPtr]::Zero,[int]$originalWindow.Left,[int]$originalWindow.Top,[int]$originalWindow.Width,[int]$originalWindow.Height,0x0040)){throw 'Window restore failed'}
  Start-Sleep -Milliseconds 400
  Write-Host 'PASS: narrow report mouse drags, shared group widths, independent tabs, retained column widths, December/January guidance and original date fields'
  Click 'editf2026-12'
  Capture 'forecast-reference-menu'
  [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
  Start-Sleep -Milliseconds 300
  Click 'reportTab2'
  $null=Find 'actualYearFilter'
  $null=Find 'actualStatusFilter'
  $oldNavigation=$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$monthCondition)
  if($oldNavigation -and !$oldNavigation.Current.IsOffscreen){throw 'Salary report must share confirmed report navigation design'}
  Capture 'salary-reference'
  Capture-HoverTip 'reportCell-a-2026-12-3' '2026年11月末給料分' 'tooltip-salary-cell'
  Click 'edita2026-12'
  Capture 'salary-reference-menu'
  [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
  Start-Sleep -Milliseconds 300
  Stop-App
  $data=$regularData
  Start-App
  $r=(Find 'nav3').Current.BoundingRectangle
  Mouse-ClickAt ([int]($r.Left+$r.Width/2)) ([int]($r.Top+$r.Height/2))
  Move-CursorAway
  Assert-NavFill 'nav3' 235
  Assert-NavFill 'nav1' 255
  Assert-Text 'displayMonth' '2032年3月'
  foreach($case in @(
    @('monthPrev','2032年3月','2032年2月'),
    @('monthNext','2032年2月','2032年3月'),
    @('yearPrev','2032年3月','2031年3月'),
    @('yearNext','2031年3月','2032年3月')
  )){
    $id=$case[0];$old=$case[1];$expected=$case[2]
    $r=(Find $id).Current.BoundingRectangle
    $x=[int]($r.Left+$r.Width/2);$y=[int]($r.Top+$r.Height/2)
    Move-CursorAway
    Assert-PeriodOutline $id
    Mouse-ClickAt $x ([int]($r.Top-3))
    Assert-Text 'displayMonth' $old
    Mouse-ClickAt $x ([int]($r.Bottom+3))
    Assert-Text 'displayMonth' $old
    Mouse-ClickAt $x $y
    Assert-Text 'displayMonth' $expected
    Move-CursorAway
    Capture ("navigation-after-"+$id)
    Assert-PeriodOutline $id
    $after=(Find $id).Current.BoundingRectangle
    if([Math]::Abs($after.Height-$r.Height) -gt 1){throw "Period button height changed after click: $id"}
  }
  Capture 'navigation-settings-after-click'
  $r=(Find 'nav1').Current.BoundingRectangle
  Mouse-ClickAt ([int]($r.Left+$r.Width/2)) ([int]($r.Top+$r.Height/2))
  Move-CursorAway
  Assert-NavFill 'nav1' 235
  Assert-NavFill 'nav3' 255
  Capture 'navigation-audit-selected'
  Write-Host 'PASS: real mouse clicks on all four period pills, no outside hit, no persistent visual outline, gray active tab'
  Click 'nav3'
  Set-Field 'first' '45000'
  Set-Field 'second' '33000'
  Set-Field 'rent' '42000'
  Set-Field 'special' '1000'
  Set-Field 'city' '架空市'
  Capture 'settings'
  foreach($id in @('changeStorage','openStorage','importStorage','restoreStorage','restoreLegacyMonth')){
    $el=Find $id
    if(!$el.Current.IsEnabled){throw "Storage action disabled: $id"}
    $null=$el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
  }
  $scroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,100)}
  Capture 'storage-settings'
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
  $overviewScroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if($overviewScroll.Current.VerticallyScrollable){$overviewScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 300}
  Assert-Text 'overallVerdict' '一致'
  Assert-Text 'overallDiff' '差額：0 円'
  Assert-Text 'sSettlement' '-1,900 円'
  Assert-Text 'actualAmount' '実績収入認定額  8,600 円'
  # Navigation and headline verdict must be visible immediately; the approved
  # spacious content below them may require ordinary vertical scrolling.
  foreach($id in @('nav0','reportTab1','reportTab2','nav1','nav2','nav3','overallVerdict')){
    $el=Find $id
    $r=$el.Current.BoundingRectangle;$w=$script:w.Current.BoundingRectangle
    if($el.Current.IsOffscreen -or $r.IsEmpty -or $r.Top -lt $w.Top -or $r.Bottom -gt $w.Bottom -or $r.Left -lt $w.Left -or $r.Right -gt $w.Right){throw "Required headline element clipped: $id $r"}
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

  Assert-AuditReachable 'postDiff'
  Assert-AuditReachable 'totalDiff'
  $auditScroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if((Find 'postDiff').Current.IsOffscreen -or (Find 'totalDiff').Current.IsOffscreen){throw 'Difference captions not visible together'}
  foreach($id in @('postDiff','totalDiff')){
    $dRect=(Find $id).Current.BoundingRectangle
    $labelRect=(Find ($id+'Label')).Current.BoundingRectangle
    $gap=$dRect.Left-$labelRect.Right
    if($dRect.IsEmpty -or $labelRect.IsEmpty -or [Math]::Abs(($dRect.Top+$dRect.Bottom-$labelRect.Top-$labelRect.Bottom)/2) -gt 2 -or $gap -lt 16 -or $gap -gt 40){throw "Difference result not adjacent to its upper caption: $id (gap=$gap)"}
    Write-Host "PASS: $id upper row, caption gap=$gap"
  }
  if($auditScroll.Current.VerticallyScrollable){$auditScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 200}
  Assert-Text 'jumpForecastTitle' '当月の見込み収入認定額の計算'
  Assert-Text 'jumpActualTitle' '前月分の精算'
  Capture 'monthly'
  Capture-HoverTip 'notice' '役所の計算書の⑧支給額を入力' 'tooltip-monthly-input'
  Set-Field 'notice' '125700'
  Assert-Text 'overallVerdict' '不一致'
  Capture 'monthly-mismatch'
  Set-Field 'notice' ''
  Assert-Text 'overallVerdict' '判定保留'
  Capture 'monthly-pending'
  Set-Field 'notice' '124700'
  Assert-Text 'overallVerdict' '一致'
  Click 'jumpForecast'
  Capture 'forecast'
  Click 'nav1'
  $overviewScroll=(Find 'pageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
  if($overviewScroll.Current.VerticallyScrollable){$overviewScroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 300}
  Click 'jumpActual'
  Capture 'settlement'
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
  Capture 'checklist'
  Click 'reportTab1'
  Capture 'estimate-list'
  Click 'reportTab2'
  Capture 'actual-list'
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
  Click 'nav2'
  Capture 'history'
  Stop-App
  # Separate chronological fixture for effective-month settings tests.
  $data=Join-Path $env:RUNNER_TEMP ('welfare-rate-'+[Guid]::NewGuid())
  Start-App '2026-12'
  Click 'nav3'
  Set-Field 'first' '45000'
  Set-Field 'second' '33000'
  Set-Field 'special' '1000'
  Set-Field 'count' '1'
  Set-Field 'age' '45'
  Set-Field 'rent' '30000'
  (Find 'verifiedProfile').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
  Click 'nav1'
  Set-Field 'sfGross' '0'
  Set-Field 'sAdjOverride' '0'
  Assert-Text 'sMin' '104,210 円'
  Assert-Text 'sAid' '期末 11,890 円 ＋ 調整 0 円'
  Assert-Text 'sTotal' '116,100 円'
  Capture 'verified-rates'
  Set-Field 'sTerm' '10000'
  Assert-Text 'sTotal' '114,210 円'
  Set-Field 'sTerm' ''
  Assert-Text 'sTotal' '116,100 円'
  Click 'yearNext'
  Assert-Text 'sMin' '未確定'
  Click 'yearPrev'
  Assert-Text 'sMin' '104,210 円'
  Click 'nav3'
  (Find 'verifiedProfile').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
  Assert-Field 'first' '45000'
  Assert-Field 'second' '33000'
  Click 'nav1'
  Assert-Text 'sMin' '109,000 円'
  Click 'monthNext'
  Click 'nav3'
  Set-Field 'rent' '31000'
  Click 'nav1'
  Set-Field 'sfGross' '0'
  Set-Field 'sAdjOverride' '0'
  Assert-Text 'sMin' '110,000 円'
  Set-Field 'saGross' '20000'
  Set-Field 'saBasic' '15600'
  Set-Field 'saTransit' '0'
  Assert-Text 'sNew' '104,600 円'
  Click 'monthPrev'
  Assert-Text 'sMin' '109,000 円'
  Click 'nav3'
  Assert-Field 'rent' '30000'
  Set-Field 'rent' '29000'
  Click 'nav1'
  Assert-Text 'sMin' '108,000 円'
  Click 'monthNext'
  Assert-Text 'sMin' '110,000 円'
  Assert-Text 'sNew' '103,600 円'
  Stop-App
  Start-App '2026-12'
  Assert-Text 'sMin' '108,000 円'
  Click 'monthNext'
  Assert-Text 'sMin' '110,000 円'
  Click 'monthNext'
  Assert-Text 'sMin' '110,000 円'
  Stop-App
  # Import through the actual executable, then open the separate candidate.
  $legacy=Join-Path $env:RUNNER_TEMP ('welfare-old-'+[Guid]::NewGuid())
  New-Item -ItemType Directory $legacy | Out-Null
  $candidate=Join-Path $env:RUNNER_TEMP ('welfare-imported-'+[Guid]::NewGuid())
  $raw=New-Object byte[] (32+(12+65)*160)
  function Write-Cell([int]$offset,[string]$value){
    $bytes=[System.Text.Encoding]::Unicode.GetBytes($value)
    [Array]::Copy($bytes,0,$raw,$offset,$bytes.Length)
  }
  Write-Cell 0 'WAV17'
  Write-Cell 16 'WAS02'
  $oldSettings=@('架空市','5','6','1','45','','','','','30000','5','0')
  for($i=0;$i -lt $oldSettings.Length;$i++){Write-Cell (32+$i*160) $oldSettings[$i]}
  Write-Cell (32+(12+1)*160) '40000'
  Write-Cell (32+(12+2)*160) '2000'
  Write-Cell (32+(12+17)*160) '0'
  Write-Cell (32+(12+31)*160) '95610'
  $oldPath=Join-Path $legacy 'v02-2026-12.dat'
  [IO.File]::WriteAllBytes($oldPath,$raw)
  $historyText="--- v0.20.0 2026/12/01 01:02:03 UTC ---`r`n架空の旧計算履歴"
  [IO.File]::WriteAllText((Join-Path $legacy 'history-2026-12.txt'),$historyText,[System.Text.Encoding]::Unicode)
  # A real old-format UTF-16 file without recognized headers, as seen in the report.
  $oldLongHistory=Join-Path $legacy 'history-2027-01.txt'
  $oldLongText="旧版長文先頭`r`n"+("設定 年齢：1人目 = 45`r`n最低生活費 自分=103210 役所=未入力`r`n"*15000)+"旧版長文末尾"
  [IO.File]::WriteAllText($oldLongHistory,$oldLongText,[System.Text.Encoding]::Unicode)
  $oldLongHash=(Get-FileHash $oldLongHistory -Algorithm SHA256).Hash
  $before=(Get-FileHash $oldPath -Algorithm SHA256).Hash
  $import=Start-Process $Exe -ArgumentList @('--import-legacy',('"{0}"' -f $legacy),'--data-dir',('"{0}"' -f $candidate)) -PassThru
  if(!$import.WaitForExit(15000)){Stop-Process -Id $import.Id -Force;throw 'Import did not exit'}
  if($import.ExitCode -ne 0){throw "Import exited $($import.ExitCode)"}
  if((Get-FileHash $oldPath -Algorithm SHA256).Hash -ne $before){throw 'Original modified'}
  if((Get-FileHash (Join-Path $candidate 'LegacyOriginals/v02-2026-12.dat') -Algorithm SHA256).Hash -ne $before){throw 'Archive differs'}
  $data=$candidate
  Start-App '2026-12'
  Assert-Text 'sMin' '104,210 円'
  Assert-Text 'sEstimate' '20,400 円'
  Assert-Text 'sTotal' '95,700 円'
  Assert-Field 'notice' '95610'
  Capture 'legacy-import-candidate'
  Click 'nav2'
  $null=Find 'openLegacyHistory'
  $cond=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'旧版 2026-12-01 01:02:03 UTC')
  if(!$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)){throw 'Migrated history not displayed'}
  Capture 'legacy-history'
  Click 'monthNext'
  Assert-Text 'displayMonth' '2027年1月'
  $null=Find 'openLegacyHistory'
  $null=Find 'historyPageInfo'
  $texts=@($script:w.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Text))|ForEach-Object{$_.Current.Name})
  if(!($texts|Where-Object{$_ -like '旧版長文先頭*'})){throw 'Unstructured legacy history preview missing'}
  if($texts|Where-Object{$_.Length -gt 181 -or $_ -like '*旧版長文末尾*'}){throw 'Unstructured legacy full text leaked into the list'}
  if((Get-FileHash (Join-Path $candidate 'LegacyOriginals/history-2027-01.txt') -Algorithm SHA256).Hash -ne $oldLongHash){throw 'Long legacy original differs'}
  if((Get-FileHash $oldLongHistory -Algorithm SHA256).Hash -ne $oldLongHash){throw 'Original long history changed'}
  Capture 'legacy-long-history-compact'
  Click 'monthPrev'
  Click 'nav1'
  Set-Field 'notice' '95611'
  Click 'save'
  Stop-App
  $restore=Join-Path $env:RUNNER_TEMP ('welfare-restored-'+[Guid]::NewGuid())
  $live=Join-Path $candidate 'preview-state.json'
  $liveHash=(Get-FileHash $live -Algorithm SHA256).Hash
  $backupHash=(Get-FileHash ($live+'.bak') -Algorithm SHA256).Hash
  $recovery=Start-Process $Exe -ArgumentList @('--restore-backup',('"{0}"' -f $candidate),'--data-dir',('"{0}"' -f $restore)) -PassThru
  if(!$recovery.WaitForExit(15000)){Stop-Process -Id $recovery.Id -Force;throw 'Recovery did not exit'}
  if($recovery.ExitCode -ne 0){throw "Recovery exited $($recovery.ExitCode)"}
  if((Get-FileHash $live -Algorithm SHA256).Hash -ne $liveHash){throw 'Live state modified'}
  if((Get-FileHash (Join-Path $restore 'preview-state.json') -Algorithm SHA256).Hash -ne $backupHash){throw 'Restored state differs'}
  $data=$restore
  Start-App '2026-12'
  Assert-Field 'notice' '95610'
  Assert-Text 'sTotal' '95,700 円'
  Stop-App
  # Actual settings-page interaction and persistence after restart, not CLI import.
  $data=Join-Path $env:RUNNER_TEMP ('welfare-gui-'+[Guid]::NewGuid())
  $parent=Join-Path $env:RUNNER_TEMP ('welfare-gui-target-'+[Guid]::NewGuid())
  $pref=Join-Path $env:RUNNER_TEMP ('welfare-gui-pref-'+[Guid]::NewGuid()+'.txt')
  New-Item -ItemType Directory $parent | Out-Null
  Start-App '2032-03' $pref
  Set-Field 'notice' '34567'
  Click 'save'
  $sourceHash=(Get-FileHash (Join-Path $data 'preview-state.json') -Algorithm SHA256).Hash
  Click 'nav3'
  Write-Host 'Testing storage cancellation'
  Click 'changeStorage'
  $cancel=Wait-Dialog '新しい保存フォルダーを作成する場所を選択'
  Focus-Dialog $cancel
  [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
  Start-Sleep -Milliseconds 700
  if(!$script:w.Current.IsEnabled){throw 'Cancellation did not close the dialog'}
  if(Test-Path $pref){throw 'Cancelled folder choice changed preference'}
  if((Get-FileHash (Join-Path $data 'preview-state.json') -Algorithm SHA256).Hash -ne $sourceHash){throw 'Cancelled choice changed saved data'}
  Write-Host 'Testing storage confirmation'
  Click 'changeStorage'
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $parent
  Write-Host 'Folder selected; testing confirmation dialog'
  $confirm=Wait-Dialog '保存先の確認'
  Dialog-Button $confirm '6'
  for($i=0;$i -lt 40 -and !(Test-Path $pref);$i++){Start-Sleep -Milliseconds 250}
  if(!(Test-Path $pref)){throw 'GUI did not persist storage preference'}
  $chosen=[IO.File]::ReadAllText($pref)
  if((Split-Path -Parent $chosen) -ne $parent){throw "Wrong selected folder: $chosen"}
  if((Get-FileHash (Join-Path $data 'preview-state.json') -Algorithm SHA256).Hash -ne $sourceHash){throw 'GUI changed original state'}
  Click 'nav1'
  Assert-Field 'notice' '34567'
  Set-Field 'notice' '45678'
  Click 'save'
  Stop-App
  Start-App '2032-03' $pref
  Assert-Field 'notice' '45678'
  Stop-App
  if((Get-FileHash (Join-Path $data 'preview-state.json') -Algorithm SHA256).Hash -ne $sourceHash){throw 'Restart changed original state'}
  # Rename the selected directory while closed, retaining exact file identity.
  $renamed=Join-Path $parent 'renamed-data'
  Move-Item -LiteralPath $chosen -Destination $renamed
  Start-App '2032-03' $pref
  Assert-Field 'notice' '45678'
  if([IO.File]::ReadAllText($pref) -ne $renamed){throw 'Renamed folder not remembered'}
  if(Test-Path $chosen){throw 'Previous path recreated'}
  # Resize once, close, then launch without the test's usual forced size.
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
  if([Math]::Abs($beforeSize.Width-$afterSize.Width) -gt 2 -or [Math]::Abs($beforeSize.Height-$afterSize.Height) -gt 2){throw "Window size not restored: $beforeSize / $afterSize"}
  Assert-Field 'notice' '45678'
  # Exercise the GUI-selected folder while settings remain open, without input or save.
  Click 'nav3'
  Assert-VisibleStoragePath $renamed $pref
  $stateBeforeRename=(Get-FileHash (Join-Path $renamed 'preview-state.json') -Algorithm SHA256).Hash
  $liveRenamed=Join-Path $parent '名称変更 保存先'
  Move-Item -LiteralPath $renamed -Destination $liveRenamed
  Assert-VisibleStoragePath $liveRenamed $pref
  if(Test-Path $renamed){throw 'Old directory recreated before save'}
  if((Get-FileHash (Join-Path $liveRenamed 'preview-state.json') -Algorithm SHA256).Hash -ne $stateBeforeRename){throw 'Idle rename changed saved data'}
  Capture 'storage-live-rename'
  # A different folder at the old name must not be treated as the original.
  New-Item -ItemType Directory -Path $renamed | Out-Null
  Copy-Item (Join-Path $data 'preview-state.json') (Join-Path $renamed 'preview-state.json')
  $decoyHash=(Get-FileHash (Join-Path $renamed 'preview-state.json') -Algorithm SHA256).Hash
  Click 'nav1'
  Set-Field 'notice' '56789'
  Click 'save'
  if([IO.File]::ReadAllText($pref) -ne $liveRenamed){throw 'Live rename not followed'}
  if((Get-FileHash (Join-Path $renamed 'preview-state.json') -Algorithm SHA256).Hash -ne $decoyHash){throw 'Unrelated folder overwritten'}
  Stop-App
  $renamedParent=$parent+' 親変更'
  Move-Item -LiteralPath $parent -Destination $renamedParent
  $liveRenamed=Join-Path $renamedParent '名称変更 保存先'
  $renamed=Join-Path $renamedParent 'renamed-data'
  Start-App '2032-03' $pref
  Assert-Field 'notice' '56789'
  Click 'nav3'
  Assert-VisibleStoragePath $liveRenamed $pref
  if(Test-Path $parent){throw 'Previous parent recreated'}
  if((Get-FileHash (Join-Path $renamed 'preview-state.json') -Algorithm SHA256).Hash -ne $decoyHash){throw 'Decoy changed after restart'}
  Capture 'storage-parent-rename-restart'
  Write-Host 'PASS: GUI-selected folder follows idle rename and closed parent rename; decoy and original untouched'
  # Re-select an existing data folder via the ordinary change-storage button.
  Click 'nav3'
  Click 'changeStorage'
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $data
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Start-Sleep -Milliseconds 500
  if([IO.File]::ReadAllText($pref) -ne $data){throw 'Existing folder was not selected directly'}
  if(@(Get-ChildItem $data -Directory -Filter 'WelfareAudit-*').Count -ne 0){throw 'Unexpected nested folder'}
  Click 'nav1'
  Assert-Field 'notice' '34567'
  Stop-App
  Write-Host 'PASS: directory rename closed/live, direct existing folder selection, restored window dimensions and difference row alignment'
  # Exercise all remaining storage actions through the real settings controls.
  # The previously generated legacy and candidate records are synthetic.
  $data=$candidate
  $pref=Join-Path $env:RUNNER_TEMP ('welfare-recovery-pref-'+[Guid]::NewGuid()+'.txt')
  $parent=Join-Path $env:RUNNER_TEMP ('welfare-recovery-target-'+[Guid]::NewGuid())
  New-Item -ItemType Directory $parent | Out-Null
  Start-App '2026-12' $pref
  Assert-Field 'notice' '95611'
  Click 'nav3'
  Write-Host 'Testing GUI backup restore'
  Click 'restoreStorage'
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $parent
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Start-Sleep -Milliseconds 600
  $guiRestore=[IO.File]::ReadAllText($pref)
  if((Split-Path -Parent $guiRestore) -ne $parent){throw 'Unexpected GUI restore destination'}
  if((Get-FileHash (Join-Path $guiRestore 'preview-state.json') -Algorithm SHA256).Hash -ne $backupHash){throw 'GUI backup restore differs from original backup'}
  Click 'nav1'
  Assert-Field 'notice' '95610'
  Stop-App
  Start-App '2026-12' $pref
  Assert-Field 'notice' '95610'
  Click 'nav3'
  Write-Host 'Testing GUI open existing data'
  Click 'openStorage'
  Choose-NativeFolder '新版の保存フォルダーを選択' $candidate
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Start-Sleep -Milliseconds 600
  if([IO.File]::ReadAllText($pref) -ne $candidate){throw 'Existing folder preference differs'}
  Click 'nav1'
  Assert-Field 'notice' '95611'
  Click 'nav3'
  Write-Host 'Testing GUI legacy monthly restore cancellation'
  Click 'restoreLegacyMonth'
  $dialog=Wait-Dialog '2026年12月分の旧版バックアップを選択'
  Focus-Dialog $dialog
  [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
  Start-Sleep -Milliseconds 600
  if(!$script:w.Current.IsEnabled -or [IO.File]::ReadAllText($pref) -ne $candidate){throw 'Legacy month restore cancellation failed'}
  Write-Host 'Testing GUI legacy monthly restore'
  Click 'restoreLegacyMonth'
  $dialog=Wait-Dialog '2026年12月分の旧版バックアップを選択'
  Focus-Dialog $dialog
  [System.Windows.Forms.SendKeys]::SendWait('%n')
  [System.Windows.Forms.SendKeys]::SendWait('^a')
  [System.Windows.Forms.Clipboard]::SetText($oldPath)
  [System.Windows.Forms.SendKeys]::SendWait('^v')
  Start-Sleep -Milliseconds 300
  Dialog-Button $dialog '1'
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $parent
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Start-Sleep -Milliseconds 600
  $guiMonth=[IO.File]::ReadAllText($pref)
  if($guiMonth -eq $candidate -or $guiMonth -eq $guiRestore){throw 'Monthly recovery overwrote previous destination'}
  $recoveryFiles=@(Get-ChildItem (Join-Path $guiMonth 'RecoveryOriginals') -Recurse -File -Filter 'v02-2026-12.dat')
  if($recoveryFiles.Count -ne 1 -or (Get-FileHash $recoveryFiles[0].FullName -Algorithm SHA256).Hash -ne $before){throw 'Missing or changed monthly recovery original'}
  Click 'nav1'
  Assert-Field 'notice' '95610'
  Assert-Text 'sTotal' '95,700 円'
  Stop-App
  Start-App '2026-12' $pref
  Assert-Field 'notice' '95610'
  Click 'nav3'
  Write-Host 'Testing GUI legacy import'
  Click 'importStorage'
  Choose-NativeFolder '旧版の保存フォルダーを選択' $legacy
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $parent
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Dialog-Button (Wait-Dialog '取り込み完了') '2'
  $guiImport=[IO.File]::ReadAllText($pref)
  if(!(Test-Path (Join-Path $guiImport 'migration-report.json'))){throw 'GUI import report missing'}
  if((Get-FileHash (Join-Path $guiImport 'LegacyOriginals/v02-2026-12.dat') -Algorithm SHA256).Hash -ne $before){throw 'GUI imported original changed'}
  Click 'nav1'
  Assert-Field 'notice' '95610'
  Assert-Text 'sTotal' '95,700 円'
  Stop-App
  if((Get-FileHash $live -Algorithm SHA256).Hash -ne $liveHash){throw 'GUI recovery changed live original'}
  if((Get-FileHash ($live+'.bak') -Algorithm SHA256).Hash -ne $backupHash){throw 'GUI recovery changed original backup'}
  if((Get-FileHash $oldPath -Algorithm SHA256).Hash -ne $before){throw 'GUI recovery changed original legacy record'}
  Write-Host 'PASS: actual WPF input, recalculation, navigation, persistence, verified-rate profile, isolated legacy import, backup recovery, GUI folder switching, open, import and legacy monthly recovery'
  # Test real startup preferences ONLY on a disposable GitHub-hosted Windows runner.
  if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Normal profile test requires a disposable hosted runner'}
  $profileRoot=Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'WelfareAudit'
  if(Test-Path -LiteralPath $profileRoot){throw 'Refusing to test on an existing profile'}
  $normalParent=Join-Path $env:RUNNER_TEMP ('welfare-normal-'+[Guid]::NewGuid())
  New-Item -ItemType Directory -Path $normalParent | Out-Null
  $normalPref=Join-Path $profileRoot 'wpf-storage-location.txt'
  Start-App '2032-03' '' $true $true
  Set-Field 'notice' '67890'
  Click 'save'
  if(!(Test-Path -LiteralPath $normalPref)){throw 'Normal startup preference missing'}
  Click 'nav3'
  Click 'changeStorage'
  Choose-NativeFolder '新しい保存フォルダーを作成する場所を選択' $normalParent
  Dialog-Button (Wait-Dialog '保存先の確認') '6'
  Start-Sleep -Milliseconds 700
  $normalChosen=[IO.File]::ReadAllText($normalPref)
  if((Split-Path -Parent $normalChosen) -ne $normalParent){throw 'Normal GUI storage selection failed'}
  Assert-VisibleStoragePath $normalChosen $normalPref
  Assert-Text 'storageFooterMessage' ('保存先：'+$normalChosen)
  $normalRenamed=Join-Path $normalParent '実使用設定 リネーム'
  Move-Item -LiteralPath $normalChosen -Destination $normalRenamed
  Assert-VisibleStoragePath $normalRenamed $normalPref
  Assert-Text 'storageFooterMessage' ('保存先：'+$normalRenamed)
  Capture 'storage-normal-live-rename'
  $normalState=Join-Path $normalRenamed 'welfare-state.sqlite3'
  $beforeHash=(Get-FileHash -LiteralPath $normalState -Algorithm SHA256).Hash
  $script:p.Refresh()
  $cpuBefore=$script:p.TotalProcessorTime.TotalMilliseconds
  $clock=[Diagnostics.Stopwatch]::StartNew()
  Start-Sleep -Seconds 12
  $script:p.Refresh()
  $cpuMs=$script:p.TotalProcessorTime.TotalMilliseconds-$cpuBefore
  $cpuPct=100*$cpuMs/$clock.Elapsed.TotalMilliseconds
  Write-Host ("Idle storage polling CPU: {0:N3}% of one logical CPU, elapsed={1:N0}ms, CPU={2:N1}ms" -f $cpuPct,$clock.Elapsed.TotalMilliseconds,$cpuMs)
  if($cpuPct -gt 2){throw 'Idle CPU exceeds 2 percent of one logical CPU'}
  if((Get-FileHash -LiteralPath $normalState -Algorithm SHA256).Hash -ne $beforeHash){throw 'Idle polling modified data'}
  Stop-App
  $normalNewParent=$normalParent+'-renamed'
  Move-Item -LiteralPath $normalParent -Destination $normalNewParent
  $normalRenamed=Join-Path $normalNewParent '実使用設定 リネーム'
  Start-App '2032-03' '' $true $true
  Assert-Field 'notice' '67890'
  Click 'nav3'
  Assert-VisibleStoragePath $normalRenamed $normalPref
  Capture 'storage-normal-restart'
  if(Test-Path -LiteralPath $normalParent){throw 'Old normal parent recreated'}
  Stop-App
  Write-Host 'PASS: normal SQLite startup preference, GUI-selected rename while idle, parent rename after shutdown, idle CPU and data preservation'

  # Upgrade a real normal-startup preference pointing at a legacy JSON directory.
  $oldJsonDir=Join-Path $normalNewParent '旧保存先'
  New-Item -ItemType Directory -Path $oldJsonDir | Out-Null
  $oldJson=Join-Path $oldJsonDir 'preview-state.json'
  $legacyFixture=@{Schema=1;Settings=@{};Months=@{'2032-03'=@{notice='24680'}};History=@(@{Timestamp='2032-03-01 12:00:00';Month='2032-03';Description='Original history before upgrade'})}
  $legacyFixture | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $oldJson -Encoding UTF8
  Copy-Item -LiteralPath $oldJson -Destination ($oldJson+'.bak')
  $originalHash=(Get-FileHash -LiteralPath $oldJson -Algorithm SHA256).Hash
  [IO.File]::WriteAllText($normalPref,$oldJsonDir)
  Start-App '2032-03' '' $true $true
  Assert-Field 'notice' '24680'
  $upgraded=[IO.File]::ReadAllText($normalPref)
  if($upgraded -eq $oldJsonDir -or !(Test-Path (Join-Path $upgraded 'welfare-state.sqlite3'))){throw 'Ordinary startup failed to choose SQLite candidate'}
  foreach($path in @($oldJson,($oldJson+'.bak'),(Join-Path $upgraded 'MigrationOriginals/preview-state.json'),(Join-Path $upgraded 'MigrationOriginals/preview-state.json.bak'))){
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $originalHash){throw 'Ordinary upgrade lost or changed source'}
  }
  Click 'nav2'
  $cond=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Original history before upgrade')
  if(!$script:w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)){throw 'Ordinary upgrade lost history'}
  Click 'nav1'
  Set-Field 'notice' '24681'
  Click 'save'
  Stop-App
  Start-App '2032-03' '' $true $true
  Assert-Field 'notice' '24681'
  if([IO.File]::ReadAllText($normalPref) -ne $upgraded){throw 'Restart repeated migration'}
  Stop-App
  if((Get-FileHash -LiteralPath $oldJson -Algorithm SHA256).Hash -ne $originalHash){throw 'SQLite save changed old source'}
  Write-Host 'PASS: ordinary startup upgrade, original JSON and backup preservation, restart without duplicate migration'
}finally{
  if($script:p -and !$script:p.HasExited){Stop-Process -Id $script:p.Id -Force}
}
