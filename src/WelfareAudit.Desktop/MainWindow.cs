using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WelfareAudit.Core;

namespace WelfareAudit.Desktop;

public sealed class MainWindow : Window
{
    private Store store;
    private readonly string? locationPreference;
    private readonly string? windowPreference;
    private readonly bool normalStartup;
    private readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromMilliseconds(650)};
    private readonly DispatcherTimer storageTimer = new(){Interval=TimeSpan.FromSeconds(2)};
    private TextBlock? storagePathText;
    private string? storageTrackingError;
    private readonly StackPanel page=new();
    private readonly ScrollViewer scroll=new();
    private readonly TextBlock title=new(), status=new();
    private readonly List<Button> nav=new();
    private readonly Brush success=B("#008C00"), danger=B("#B91C1C"), pending=B("#B45309");
    private readonly TextBlock resultIcon=new(), resultWord=new();
    private readonly Border resultCircle=new();
    private readonly TextBlock savedMessage=new();
    private readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(4)};
    private readonly Border toast=new(){Visibility=Visibility.Collapsed};
    private readonly TextBlock toastDetail=new();
    private readonly TextBlock monthLabel=new();
    private readonly DockPanel forecastHeader=new(){Margin=new(24,20,24,12)};
    private DockPanel normalHeader=null!,saveFooter=null!;
    private int? forecastDisplayYear;
    private int forecastDisplayRange;
    private int reportFilter=0;
    private int? actualDisplayYear;
    private int actualDisplayRange;
    private int actualReportFilter;
    // Independent column proportions for the two report tabs, retained during this session.
    private readonly double[] forecastColumnWidths={.95,1.07,1.29,1.31,1,1.28,1.17,1.15,.45};
    private readonly double[] actualColumnWidths={.95,1.07,1.29,1.31,1,1.28,1.17,1.15,.45};
    private readonly Dictionary<string,TextBlock> outputs=new();
    private DateOnly month;
    private int tab=1, sub=0;
    // Session-only actual vertical offsets, one per navigation tab.
    private readonly Dictionary<int,double> scrollPositions=new();
    private const int HistoryPageSize=50;
    private int historyPage;
    private int SelectedTab=>tab==0?sub:tab+2;
    private bool dirty,building,draftOwned;
    private string lastError="";
    private readonly Brush ink=B("#18181B"), muted=B("#62626B"), line=B("#E4E4E7"), white=B("#FFFFFF");
    private static Brush B(string color)=>(Brush)new BrushConverter().ConvertFromString(color)!;
    private static string Key(DateOnly d)=>d.ToString("yyyy-MM",CultureInfo.InvariantCulture);
    private static string YM(DateOnly d)=>$"{d.Year}年{d.Month}月";
    // Report month, never the work month, pay month or benefit month.
    private static string ReportDue(DateOnly d,bool forecast)=>new DateOnly(d.Year,d.Month,10).ToString("yyyy/MM/dd",CultureInfo.InvariantCulture)+(forecast?"":"まで");
    private static string Pay(DateOnly d)=>$"{d.Year}年{d.Month}月末給料分";
    private static string Money(long? n)=>n is long v?$"{v:N0} 円":"未確定";
    private static string Difference(long? n)=>n is long v?(v==0?"0 円（一致）":$"{v:+#,0;-#,0;0} 円（不一致）"):"判定保留";
    private string M(string field,DateOnly? d=null)=>store.Get(Key(d??month),field);
    private string S(string field,DateOnly? d=null)=>store.SettingForMonth(Key(d??month),field);
    public MainWindow(string[] args)
    {
        string? Arg(string name){int i=Array.IndexOf(args,name);return i>=0&&i+1<args.Length?args[i+1]:null;}
        var defaultDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WelfareAudit","WpfPreview");
        var explicitDir=Arg("--data-dir");
        // Explicit preference path is used by isolated Windows integration tests.
        // Ordinary --data-dir never changes the normal startup preference.
        var isolatedPreference=explicitDir is not null?Arg("--storage-preference"):null;
        locationPreference=isolatedPreference??(explicitDir is null?Path.Combine(Path.GetDirectoryName(defaultDir)!,"wpf-storage-location.txt"):null);
        normalStartup=explicitDir is null;
        windowPreference=locationPreference is null?null:locationPreference+".window.json";
        string resolved;
        bool migrated=false;
        // Serialize ordinary startup selection and migration within this Windows session.
        using(var startupLock=normalStartup?new System.Threading.Mutex(false,@"Local\WelfareAudit-StorageStartup"):null)
        {
            bool locked=false;
            try
            {
                if(startupLock is not null){
                    try{locked=startupLock.WaitOne(TimeSpan.FromSeconds(30));}
                    catch(System.Threading.AbandonedMutexException){locked=true;}
                    if(!locked)throw new IOException("別の起動処理が保存先を確認中です。");
                }
                try{resolved=Store.ResolveFolder(explicitDir??defaultDir,locationPreference);}
                catch(InvalidDataException) when(locationPreference is not null)
                {
                    // A renamed folder from before identity tracking was introduced
                    // cannot be identified automatically. Re-select it without copying.
                    var picker=new Microsoft.Win32.OpenFolderDialog{Title="既存の保存先を再選択",Multiselect=false};
                    if(picker.ShowDialog()!=true)throw new InvalidDataException("保存先の再選択を中止しました。元のデータは変更していません。");
                    Store.RememberFolder(locationPreference,picker.FolderName);
                    resolved=picker.FolderName;
                }
                store=normalStartup?Store.OpenForNormalUse(resolved,locationPreference!):new Store(resolved);
                migrated=!Path.GetFullPath(resolved).Equals(store.Folder,StringComparison.OrdinalIgnoreCase);
                if(normalStartup&&locationPreference is not null&&File.Exists(store.PathName)&&!File.Exists(locationPreference))
                    Store.RememberFolder(locationPreference,store.Folder);
            }
            finally{if(locked)startupLock!.ReleaseMutex();}
        }
        month=DateOnly.FromDateTime(DateTime.Today);
        if(DateOnly.TryParseExact(Arg("--month")+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d))month=d;
        month=new(month.Year,month.Month,1);
        Title="生活保護費検算";
        Width=Math.Min(1500,SystemParameters.WorkArea.Width);Height=Math.Min(850,SystemParameters.WorkArea.Height);MinWidth=860;MinHeight=560;
        WindowStartupLocation=WindowStartupLocation.CenterScreen; Background=white;
        RestoreWindowSize();
        FontFamily=new FontFamily("Yu Gothic UI"); FontSize=14;
        var root=new DockPanel();
        var header=new StackPanel{Background=white};
        var navbar=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(12,4,12,4)};
        var brand=T("▦  生活保護費検算",16,true);brand.Margin=new(0,0,16,0);navbar.Children.Add(brand);
        var version=T("v"+(typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??""),12,true);version.Margin=new(0,0,16,0);navbar.Children.Add(version);
        string[] names={"当月にやること","見込み報告一覧","給与明細報告一覧","月別支給明細・検算","計算・変更履歴","設定"};
        string[] glyphs={"⌂","▤","▤","▥","◷","⚙"};
        string[] ids={"nav0","reportTab1","reportTab2","nav1","nav2","nav3"};
        for(int i=0;i<names.Length;i++){
            int ix=i;var b=Btn(glyphs[i]+"  "+names[i],ids[i],()=>{
                if(!Save())return;
                scrollPositions[SelectedTab]=scroll.VerticalOffset;
                if(ix<=2){tab=0;sub=ix;}else{tab=ix-2;sub=0;}
                Render(scrollPositions.GetValueOrDefault(SelectedTab));
            });AutomationProperties.SetName(b,names[i]);b.Style=(Style)FindResource("TopNavigationButton");b.Padding=new(9,4,9,4);b.MinHeight=30;nav.Add(b);navbar.Children.Add(b);
        }
        header.Children.Add(new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,Child=navbar});
        header.Children.Add(new Border{Height=1,Background=line});
        var bar=new DockPanel{Margin=new Thickness(20,5,20,2)};normalHeader=bar;
        var months=new StackPanel{Orientation=Orientation.Horizontal};
        months.Children.Add(PeriodButton("前年","yearPrev",()=>Move(-12)));
        months.Children.Add(PeriodButton("‹ 前月","monthPrev",()=>Move(-1)));
        AutomationProperties.SetAutomationId(monthLabel,"displayMonth");monthLabel.FontSize=15;monthLabel.FontWeight=FontWeights.Bold;monthLabel.Margin=new(8,0,14,0);monthLabel.VerticalAlignment=VerticalAlignment.Center;months.Children.Add(monthLabel);
        months.Children.Add(PeriodButton("翌月 ›","monthNext",()=>Move(1)));
        months.Children.Add(PeriodButton("翌年","yearNext",()=>Move(12)));
        DockPanel.SetDock(months,Dock.Right);bar.Children.Add(months);
        title.FontSize=25;title.FontWeight=FontWeights.Bold;bar.Children.Add(title);header.Children.Add(bar);header.Children.Add(forecastHeader);
        status.Margin=new(20,0,20,2);status.MinHeight=18;status.Foreground=muted;status.Text=migrated?"保存データを移行しました。元の保存先は保全されています。":"";header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Background=white,LastChildFill=true,Margin=new Thickness(0),Height=46};saveFooter=footer;
        var save=Btn("今すぐ保存","save",()=>Save());save.Background=ink;save.Foreground=white;save.Margin=new(8,5,20,5);
        DockPanel.SetDock(save,Dock.Right);footer.Children.Add(save);
        AutomationProperties.SetAutomationId(savedMessage,"storageFooterMessage");savedMessage.Text="入力内容は自動保存されます";savedMessage.FontSize=12;savedMessage.Foreground=muted;savedMessage.Margin=new(20,0,0,0);savedMessage.VerticalAlignment=VerticalAlignment.Center;footer.Children.Add(savedMessage);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        scroll.Background=white;scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;scroll.Content=page;AutomationProperties.SetAutomationId(scroll,"pageScroll");
        page.Margin=new(24,4,24,16);root.Children.Add(scroll);
        var overlay=new Grid();overlay.Children.Add(root);
        var toastBody=new DockPanel();
        var closeToast=Btn("×","closeToast",()=>{toastTimer.Stop();toast.Visibility=Visibility.Collapsed;});
        closeToast.Padding=new(6,2,6,2);closeToast.BorderBrush=white;DockPanel.SetDock(closeToast,Dock.Right);toastBody.Children.Add(closeToast);
        var toastBadge=new Border{Width=26,Height=26,CornerRadius=new(13),Background=success,Margin=new(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
        toastBadge.Child=new TextBlock{Text="✓",Foreground=white,FontSize=18,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(toastBadge,Dock.Left);toastBody.Children.Add(toastBadge);
        var toastText=new StackPanel();toastText.Children.Add(T("保存しました",16,true));toastDetail.FontSize=12;toastText.Children.Add(toastDetail);toastBody.Children.Add(toastText);
        toast.Background=white;toast.BorderBrush=line;toast.BorderThickness=new(1);toast.CornerRadius=new(10);toast.Padding=new(12,8,8,8);
        toast.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=10,ShadowDepth=1,Opacity=.12};
        toast.HorizontalAlignment=HorizontalAlignment.Right;toast.VerticalAlignment=VerticalAlignment.Bottom;toast.Margin=new(0,0,20,50);toast.Child=toastBody;overlay.Children.Add(toast);
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();toast.Visibility=Visibility.Collapsed;};Content=overlay;
        timer.Tick+=(_,_)=>{timer.Stop();Save(continueEdit:System.Windows.Input.Keyboard.FocusedElement is TextBox);};
        storageTimer.Tick+=(_,_)=>{try{RefreshStorageLocation();}catch(Exception ex){ShowStorageTrackingError(ex);}};
        storageTimer.Start();
        Closing+=(_,e)=>{timer.Stop();if(!Save()){e.Cancel=true;return;}storageTimer.Stop();SaveWindowSize();};
        Render();
    }
    private sealed record WindowSize(double Width,double Height,bool Maximized);
    private void RestoreWindowSize()
    {
        if(windowPreference is null)return;
        try
        {
            var saved=System.Text.Json.JsonSerializer.Deserialize<WindowSize>(File.ReadAllText(windowPreference));
            if(saved is null||!double.IsFinite(saved.Width)||!double.IsFinite(saved.Height)||saved.Width<MinWidth||saved.Height<MinHeight)return;
            Width=Math.Max(MinWidth,Math.Min(saved.Width,SystemParameters.WorkArea.Width));
            Height=Math.Max(MinHeight,Math.Min(saved.Height,SystemParameters.WorkArea.Height));
            if(saved.Maximized)WindowState=WindowState.Maximized;
        }
        catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Text.Json.JsonException){}
    }
    private void SaveWindowSize()
    {
        if(windowPreference is null)return;
        try
        {
            var bounds=RestoreBounds;
            if(bounds.IsEmpty||!double.IsFinite(bounds.Width)||!double.IsFinite(bounds.Height)||bounds.Width<MinWidth||bounds.Height<MinHeight)return;
            Directory.CreateDirectory(Path.GetDirectoryName(windowPreference)!);
            var temp=windowPreference+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,System.Text.Json.JsonSerializer.Serialize(new WindowSize(bounds.Width,bounds.Height,WindowState==WindowState.Maximized)));
                File.Move(temp,windowPreference,true);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    private TextBlock T(string text,int size=14,bool bold=false,Brush? brush=null)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=brush??ink,VerticalAlignment=VerticalAlignment.Center};
    private Button PeriodButton(string text,string id,Action action)
    {
        var button=Btn(text,id,action);
        button.Style=(Style)FindResource("PeriodNavigationButton");
        // The visible pill itself is the entire button. External margin preserves
        // the existing 34-DIP toolbar row without an invisible 34-DIP hit target.
        button.Background=white;button.BorderBrush=line;button.BorderThickness=new(1);
        button.Height=22;button.MinHeight=22;
        button.Padding=new(9,0,9,0);button.Margin=new(0,6,6,6);
        button.VerticalAlignment=VerticalAlignment.Center;
        var label=(TextBlock)button.Content;
        label.FontSize=11;label.TextWrapping=TextWrapping.NoWrap;
        label.HorizontalAlignment=HorizontalAlignment.Center;
        label.VerticalAlignment=VerticalAlignment.Center;label.IsHitTestVisible=false;
        return button;
    }
    private Button Btn(string text,string id,Action action){var b=new Button{Margin=new(0,0,6,0)};var label=new TextBlock{Text=text};label.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding("Foreground"){Source=b});b.Content=label;AutomationProperties.SetName(b,text);AutomationProperties.SetAutomationId(b,id);b.Click+=(_,_)=>action();return b;}
    private Button DetailJump(string id,Action action)
    {
        var b=Btn("",id,action);
        // Match the approved reference: a compact black chevron, not a
        // full-width font glyph. Geometry preserves its proportions.
        b.Content=new System.Windows.Shapes.Path
        {
            Data=Geometry.Parse("M 1,1 L 7,7 L 13,1"),
            Stroke=Brushes.Black,StrokeThickness=1.6,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            StrokeLineJoin=PenLineJoin.Round,Stretch=Stretch.None,
            Width=14,Height=9,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center
        };
        AutomationProperties.SetName(b,"詳細を表示");
        b.ToolTip="詳細を表示";
        ToolTipService.SetInitialShowDelay(b,0);
        b.Background=Brushes.Transparent;b.BorderBrush=Brushes.Transparent;b.BorderThickness=new(0);
        b.MinHeight=25;b.Padding=new(8,1,8,1);b.HorizontalAlignment=HorizontalAlignment.Right;
        return b;
    }
    private DockPanel DetailHeading(string heading,string id,Action action)
    {
        var row=new DockPanel();
        var jump=DetailJump(id,action);
        DockPanel.SetDock(jump,Dock.Right);row.Children.Add(jump);
        row.Children.Add(T(heading,17,true));return row;
    }
    // Separate related controls by their enclosing block, not by per-row rules.
    private Border SectionBox(UIElement child,Thickness margin,Thickness padding)
        =>new(){Background=white,BorderBrush=B("#D9DCE1"),BorderThickness=new(1),
            CornerRadius=new(5),Padding=padding,Margin=margin,Child=child};
    private StackPanel Card(string heading,bool compact=false)
    {
        var s=new StackPanel();
        if(heading!=""){
            var label=T(heading,18,true);label.Margin=new(0,0,0,14);s.Children.Add(label);
        }
        page.Children.Add(SectionBox(s,new(0,0,0,18),compact?new(12,14,12,14):new(16,18,16,18)));
        return s;
    }
    private Grid GridCols(params double[] widths){var g=new Grid();foreach(var v in widths)g.ColumnDefinitions.Add(new(){Width=new GridLength(v,GridUnitType.Star)});return g;}
    private static void Put(Grid g,UIElement e,int col){Grid.SetColumn(e,col);g.Children.Add(e);}
    private void Out(Panel p,string id,int size=16,bool bold=true,TextAlignment align=TextAlignment.Right)
    {var t=T("未確定",size,bold);t.TextAlignment=align;t.Margin=new(0,5,0,5);AutomationProperties.SetAutomationId(t,id);outputs[id]=t;p.Children.Add(t);}
    private void Show(string id,string value){if(outputs.TryGetValue(id,out var t)){t.Text=value;t.Foreground=id is "postDiff" or "totalDiff"?value.Contains("（一致）")?success:value.Contains("（不一致）")?danger:muted:ink;}}
    // Approved reference: formula label in light gray, arithmetic in black, result bold;
    // only a negative settlement result is red. This is presentation only.
    private void ShowFormula(string id,string label,string value,bool negative=false)
    {
        if(!outputs.TryGetValue(id,out var t))return;
        t.Inlines.Clear();t.Foreground=ink;t.FontWeight=FontWeights.Normal;
        t.Inlines.Add(new System.Windows.Documents.Run(" "+label+" "){Background=B("#F4F4F5"),FontSize=12});
        t.Inlines.Add(new System.Windows.Documents.Run("  "));
        int eq=value.LastIndexOf("＝",StringComparison.Ordinal);
        if(eq<0){t.Inlines.Add(new System.Windows.Documents.Run(value));return;}
        t.Inlines.Add(new System.Windows.Documents.Run(value[..(eq+1)]+" "));
        t.Inlines.Add(new System.Windows.Documents.Run(value[(eq+1)..].Trim()){FontWeight=FontWeights.Bold,Foreground=negative?danger:ink});
    }
    private TextBox Input(string id,string initial,Action<string> write,bool number=true)
    {
        var box=new TextBox{Text=initial,TextAlignment=number?TextAlignment.Right:TextAlignment.Left,Margin=new(0,4,0,4)};
        AutomationProperties.SetAutomationId(box,id);
        box.TextChanged+=(_,_)=>{if(building)return;write(box.Text);Changed();};
        box.LostKeyboardFocus+=(_,_)=>{
            if(!building&&(dirty||store.State.PendingEdit is not null)){timer.Stop();Save();}
        };
        return box;
    }
    private void Changed(){dirty=true;status.Text="変更あり · 自動保存します";Refresh();timer.Stop();timer.Start();}
    private void Move(int delta){if(!Save())return;month=month.AddMonths(delta);scrollPositions.Clear();historyPage=0;Render();}
    private void Render(double verticalOffset=0)
    {
        building=true;try{
            if(resultCircle.Parent is Panel oldIconParent)oldIconParent.Children.Remove(resultCircle);
            if(resultWord.Parent is Panel oldWordParent)oldWordParent.Children.Remove(resultWord);
            page.Children.Clear();outputs.Clear();toastTimer.Stop();toast.Visibility=Visibility.Collapsed;
            monthLabel.Text=YM(month);
            int selected=tab==0?sub:tab+2;
            title.Text=new[]{"当月にやること","見込み報告一覧","給与明細報告一覧","月別支給明細・検算","計算・変更履歴","設定"}[selected];
            for(int i=0;i<nav.Count;i++){nav[i].Background=i==selected?B("#14000000"):Brushes.Transparent;nav[i].Foreground=ink;nav[i].BorderBrush=Brushes.Transparent;}
            bool forecast=tab==0&&sub!=0;
            normalHeader.Visibility=forecast?Visibility.Collapsed:Visibility.Visible;
            forecastHeader.Visibility=forecast?Visibility.Visible:Visibility.Collapsed;
            status.Visibility=forecast&&lastError==""?Visibility.Collapsed:Visibility.Visible;
            saveFooter.Visibility=forecast?Visibility.Collapsed:Visibility.Visible;
            normalHeader.Margin=tab==1||tab==0&&sub==0?new(20,12,20,4):new(20,5,20,2);
            page.Margin=forecast?new(20,10,20,20):new(20,12,20,20);
            forecastHeader.Children.Clear();
            if(forecast)BuildReportHeader(sub==1);
            if(tab==0)Tasks();else if(tab==1)AuditPage();else if(tab==2)History();else Settings();
        }finally{building=false;}
        Refresh();
        // Layout must reflect the newly built page before clamping to its extent.
        // Restore before the dispatcher paints; no timer or persisted preference.
        if(IsLoaded)scroll.UpdateLayout();
        scroll.ScrollToVerticalOffset(Math.Max(0,verticalOffset));
        if(IsLoaded)scroll.UpdateLayout();
    }
    private void Field(Panel p,string label,string id,string initial,Action<string> setter,bool num=true)
    {
        bool task=tab==0&&sub==0;
        var caption=T(label,13,false,muted);if(task)caption.Margin=new(0,4,0,2);
        p.Children.Add(caption);var input=Input(id,initial,setter,num);if(task)input.Margin=new(0,4,0,9);p.Children.Add(input);
    }
    private void MonthField(Panel p,string label,string field,bool num=true,DateOnly? d=null)
    {var date=d??month;Field(p,label,field,M(field,date),v=>store.Set(Key(date),field,v,label),num);}
    private void SettingField(Panel p,string label,string field,bool num=true)
    {Field(p,label,field,S(field),v=>store.SetRateInput(Key(month),field,v,label),num);}
    private void CompareRow(Panel parent,string label,string left,string right,string? leftResult=null,string? rightResult=null,string? note=null,bool compact=false)
    {
        var row=GridCols(1.05,1.25,1.25);row.Margin=new(0,5,0,5);Put(row,T(label,14),0);
        var a=new StackPanel{Margin=new(10,0,6,0),VerticalAlignment=VerticalAlignment.Center};var b=new StackPanel{Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        void Add(StackPanel panel,string field,string? result,string side)
        {
            if(result!=null){Out(panel,result);if(compact)((TextBlock)panel.Children[panel.Children.Count-1]).Margin=new(0,1,0,1);}
            else
            {
                var input=Input(field,M(field),v=>store.Set(Key(month),field,v,side+"："+label));
                AutomationProperties.SetName(input,side+"："+label);input.ToolTip=side+"："+label;
                if(compact){input.MinHeight=26;input.Height=28;input.Padding=new(6,0,6,0);input.Margin=new(0,1,0,1);}
                panel.Children.Add(input);
            }
        }
        Add(a,left,leftResult,"役所側");Add(b,right,rightResult,"自分側");
        if(note!=null&&!compact)b.Children.Add(T(note,11,false,muted));
        if(note!=null&&compact)AutomationProperties.SetHelpText(b,note);
        Put(row,a,1);Put(row,b,2);parent.Children.Add(row);

    }
    private void Columns(Panel p)
    {var g=GridCols(1.05,1.25,1.25);Put(g,T("項目",13,true,muted),0);Put(g,T("役所側（明細の記載額）",15,true),1);Put(g,T("自分側（入力・自動計算）",15,true),2);g.Margin=new(0,4,0,5);p.Children.Add(g);}
    private void AuditPage()
    {
        var top=Card("",true);
        var meta=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,12)};
        meta.Children.Add(T(YM(month)+"分",23,true));
        meta.Children.Add(T("  │  世帯："+(S("count")==""?"未設定":S("count")+"人")+"  │  年齢："+(S("age")==""?"未設定":S("age"))+"  │  住宅扶助："+(S("rent")==""?"未設定":S("rent")+"円"),13));
        top.Children.Add(meta);
        var grid=GridCols(2,2,1.12);
        foreach(var group in new[]{0,1})
        {
            var block=new StackPanel{Margin=new(8,0,16,0)};
            block.Children.Add(T(group==0?"役所の支給額":"自分の計算結果",17,true));
            var amounts=GridCols(1,1);amounts.Margin=new(0,5,0,0);
            for(int j=0;j<2;j++){
                var p=new StackPanel{Margin=new(6,1,8,0)};
                p.Children.Add(T(j==0?"精算後支給額":"総支給額",13,true));
                if(group==0&&j==1){
                    var input=Input("notice",M("notice"),v=>store.Set(Key(month),"notice",v,"役所側：総支給額"));
                    AutomationProperties.SetName(input,"役所側：⑧ 支給額（総支給額）");input.ToolTip="役所の計算書の⑧支給額を入力";
                    input.FontSize=23;input.FontWeight=FontWeights.Bold;input.MinHeight=30;input.Padding=new(4,1,4,1);p.Children.Add(input);
                }else {Out(p,group==0?"oPost":j==0?"sPost":"sTotal",25,true,TextAlignment.Left);((TextBlock)p.Children[p.Children.Count-1]).Margin=new(0,1,0,1);}
                Put(amounts,p,j);
            }
            block.Children.Add(amounts);Put(grid,block,group);
        }
        var verdict=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var resultRow=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        resultCircle.Width=26;resultCircle.Height=26;resultCircle.CornerRadius=new(13);resultCircle.Margin=new(0,0,10,0);
        resultIcon.FontSize=19;resultIcon.FontWeight=FontWeights.Bold;resultIcon.Foreground=white;
        resultIcon.HorizontalAlignment=HorizontalAlignment.Center;resultIcon.VerticalAlignment=VerticalAlignment.Center;
        if(resultCircle.Child==null)resultCircle.Child=resultIcon;resultRow.Children.Add(resultCircle);
        AutomationProperties.SetAutomationId(resultWord,"overallVerdict");resultWord.FontSize=26;resultWord.FontWeight=FontWeights.Bold;resultWord.Foreground=ink;resultRow.Children.Add(resultWord);
        verdict.Children.Add(resultRow);Out(verdict,"overallDiff",17,true,TextAlignment.Center);
        Put(grid,verdict,2);top.Children.Add(grid);
        var body=GridCols(1.65,1);
        var baseCard=new StackPanel();
        Columns(baseCard);
        CompareRow(baseCard,"① 最低生活費","oMin","",rightResult:"sMin",compact:true);
        CompareRow(baseCard,"② 前月精算額","oAdj","",rightResult:"sAdj",note:"詳細区画で変更可",compact:true);
        CompareRow(baseCard,"③ 収入認定額（見込み）","","",leftResult:"oEstimate",rightResult:"sEstimate",compact:true);
        CompareRow(baseCard,"④ その他収入","oOther","sOther",compact:true);
        CompareRow(baseCard,"⑤ 当月支給額（精算前）","","",leftResult:"oBefore",rightResult:"sBefore",compact:true);
        CompareRow(baseCard,"⑥ 精算後支給額","oPostRecorded","",rightResult:"sAfter",compact:true);
        CompareRow(baseCard,"⑦ 期末一時扶助","oTerm","sTerm",note:"自動基準モードでは空欄なら基準額、入力値があれば優先",compact:true);
        CompareRow(baseCard,"調整一時支払","oExtra","sExtra",compact:true);
        CompareRow(baseCard,"⑧ 支給額（総支給額）","","",leftResult:"oComputed",rightResult:"sComputed",compact:true);
        Out(baseCard,"oNoticeCheck",12,false,TextAlignment.Left);outputs["oNoticeCheck"].Margin=new(0,8,0,5);
        Put(body,SectionBox(baseCard,new(0,0,8,18),new(10,14,10,14)),0);
        var right=new StackPanel();
        var forecastBlock=new StackPanel();
        var actualBlock=new StackPanel();
        var months=Audit.ReportMonths(month);
        forecastBlock.Children.Add(DetailHeading("▤  当月の見込み収入認定額の計算","jumpForecast",()=>forecastSection?.BringIntoView()));
        var forecastPeriod=T($"{YM(months.ForecastWork)}勤務分（{Pay(months.ForecastPay)}）",13);forecastPeriod.Margin=new(0,5,0,3);forecastBlock.Children.Add(forecastPeriod);
        Out(forecastBlock,"forecastFormula",15,true,TextAlignment.Left);
        actualBlock.Children.Add(DetailHeading("⚖  前月分の精算","jumpActual",()=>actualSection?.BringIntoView()));
        var actualPeriod=T($"{YM(months.ActualWork)}勤務分（{Pay(months.ActualPay)}）",13);actualPeriod.Margin=new(0,5,0,3);actualBlock.Children.Add(actualPeriod);
        Out(actualBlock,"actualAmount",16,true,TextAlignment.Left);
        Out(actualBlock,"actualFormula",14,false,TextAlignment.Left);outputs["actualFormula"].Margin=new(0,8,0,8);
        Out(actualBlock,"settlementFormula",15,true,TextAlignment.Left);
        right.Children.Add(SectionBox(forecastBlock,new(0,0,0,16),new(10,14,10,14)));
        right.Children.Add(SectionBox(actualBlock,new(0,0,0,18),new(10,14,10,14)));
        right.Margin=new(8,0,0,0);Put(body,right,1);page.Children.Add(body);
        var diff=Card("",true);
        var details=GridCols(1,1);
        foreach(var (index,caption,id) in new[]{(0,"精算後支給額の差額","postDiff"),(1,"総支給額の差額","totalDiff")})
        {
            var p=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,1,15,0)};
            var label=T(caption,13,true);AutomationProperties.SetAutomationId(label,id+"Label");p.Children.Add(label);
            Out(p,id,15,true,TextAlignment.Left);
            outputs[id].Margin=new(24,5,0,5);
            Put(details,p,index);
        }
        diff.Children.Add(details);
        var aid=GridCols(1,1);
        foreach(var (index,prefix) in new[]{(0,"o"),(1,"s")}){
            var p=new StackPanel();Out(p,prefix+"Aid",12,false,TextAlignment.Left);Put(aid,p,index);
        }
        diff.Children.Add(aid);
        var f=Card("当月の見込み収入認定額の詳細");forecastSection=f;
        f.Children.Add(T($"{YM(months.ForecastWork)}勤務分（{Pay(months.ForecastPay)}）／{YM(months.Report)}報告 → {YM(month)}支給",13,false,muted));Columns(f);
        CompareRow(f,"① 常用収入見込額","ofGross","sfGross",note:"空欄なら報告から自動参照");
        CompareRow(f,"② 交通費控除","ofTransit","sfTransit",note:"空欄なら報告から自動参照");
        CompareRow(f,"③ 基礎控除（右は手動変更）","ofBasic","sfBasic");
        CompareRow(f,"③ 基礎控除（自動結果）","","",leftResult:"ofBasicShown",rightResult:"sfBasicShown");
        CompareRow(f,"④ 雇用保険","ofInsurance","sfInsurance",note:"空欄は0円");
        CompareRow(f,"⑤ 収入認定額（記載／手動変更）","ofRecognized","sfRecognized");
        CompareRow(f,"⑤ 収入認定額（再計算）","","",leftResult:"ofRec",rightResult:"sfRec");
        Out(f,"forecastRef",13,false,TextAlignment.Left);
        var a=Card("前月分の実績収入認定額・精算");actualSection=a;
        a.Children.Add(T($"{YM(months.ActualWork)}勤務分（{Pay(months.ActualPay)}）／{YM(months.Report)}明細報告 → {YM(month)}精算",13,false,muted));Columns(a);
        CompareRow(a,"① 常用収入","oaGross","saGross",note:"空欄なら報告から自動参照");
        CompareRow(a,"② 交通費控除","oaTransit","saTransit",note:"空欄なら報告から自動参照");
        CompareRow(a,"③ 基礎控除（右は手動変更）","oaBasic","saBasic");
        CompareRow(a,"③ 基礎控除（自動結果）","","",leftResult:"oaBasicShown",rightResult:"saBasicShown");
        CompareRow(a,"④ 雇用保険","oaInsurance","saInsurance");
        CompareRow(a,"⑤ 収入認定額（記載／手動変更）","oaRecognized","saRecognized");
        CompareRow(a,"⑤ 収入認定額（再計算）","","",leftResult:"oaRec",rightResult:"saRec");
        CompareRow(a,"⑥ 最低生活費（前月）","oPrevMin","sPrevMin",note:"右空欄なら前月設定");
        CompareRow(a,"⑦ 変更後支給額","","",leftResult:"oNew",rightResult:"sNew");
        CompareRow(a,"⑧ 変更前支給額（左記載）","oPrevBefore","",rightResult:"sOld");
        CompareRow(a,"⑨ 精算額（再計算）","","",leftResult:"oSettlement",rightResult:"sSettlement");
        CompareRow(a,"⑨ 精算額（記載／手動変更）","oAdjDetail","sAdjOverride",note:"役所側は②前月精算額の予備欄（②の入力を優先）");
        a.Children.Add(T("補助入力（役所の計算書に番号のない項目）",14,true));
        CompareRow(a,"その他必要経費","oaExpense","saExpense");
        CompareRow(a,"前月のその他収入","oPrevOther","sPrevOther");
        CompareRow(a,"前月の見込み収入認定額","oPrevEstimate","sPrevEstimate",note:"右空欄なら前月検算から参照");
        Out(a,"settlementNote",13,false,TextAlignment.Left);
        var c=Card("最低生活費の計算根拠");
        c.Children.Add(T(VerifiedProfileEnabled?"令和8年10月基準の限定プロファイル（単身・20～64歳・3級地-1・冬季Ⅵ区）。対象外の月は自動算出しません。":"手入力した基準額を使用します。設定から確認済みの限定プロファイルを選択できます。",13,false,muted));
        Out(c,"minFormula",15,false,TextAlignment.Left);
        Out(c,"profileTerm",13,false,TextAlignment.Left);
        MonthField(c,"対象月の自分側最低生活費（任意の上書き）","sMinOverride");
        var dates=Card("支給・参照記録");MonthField(dates,"支給・通知日","noticeDate",false);MonthField(dates,"備考","auditMemo",false);
    }
    private StackPanel? forecastSection,actualSection;
    private long? N(string v,bool signed=false)=>Audit.ParseYen(v,signed);
    private long? V(string field,DateOnly? d=null,bool signed=false)=>N(M(field,d),signed);
    private long? Fallback(string field,string reportField,DateOnly d)=>V(field,d)??V(reportField,d.AddMonths(-1));
    private bool VerifiedProfileEnabled=>S("verifiedProfile")=="1";
    private Audit.VerifiedMinimum? Profile(DateOnly d)=>S("verifiedProfile",d)=="1"?Audit.SingleAdultGrade31VI(d,N(S("count",d)),N(S("age",d)),N(S("rent",d))):null;
    private long? SelfTerm(DateOnly d)=>V("sTerm",d)??Profile(d)?.Term;
    private long? Minimum(DateOnly d)
    {
        if(V("sMinOverride",d) is long manual)return manual;
        if(S("verifiedProfile",d)=="1")return Profile(d)?.Minimum;
        var a=N(S("first",d));var b=N(S("second",d));var r=N(S("rent",d));
        if(a is null||b is null||r is null)return null;
        return a+b+r+(N(S("special",d))??0)+(V("winter",d)??0);
    }
    private Audit.Recognition Recognition(string prefix,bool actual,DateOnly d,bool official,bool useOverride)
    {
        long? gross=official?V(prefix+"Gross",d):Fallback(prefix+"Gross",actual?"aGross":"fGross",d);
        long? transit=official?V(prefix+"Transit",d):Fallback(prefix+"Transit",actual?"aTransit":"fTransit",d);
        long? basic=V(prefix+"Basic",d);long? recog=useOverride?V(prefix+"Recognized",d):null;
        if(official&&basic is null)return new(null,recog);
        return Audit.Recognize(new(gross,transit,basic,
            actual?(official?V(prefix+"Insurance",d):Fallback(prefix+"Insurance","aInsurance",d)):V(prefix+"Insurance",d),
            actual?V(prefix+"Expense",d):null,recog),actual);
    }
    private string Calculate()
    {
        var prev=month.AddMonths(-1);
        var of=Recognition("of",false,month,true,true);var sf=Recognition("sf",false,month,false,true);
        var oa=Recognition("oa",true,month,true,true);var sa=Recognition("sa",true,month,false,true);
        foreach(var (prefix,actual,isOffice,used) in new[]{("of",false,true,of),("sf",false,false,sf),("oa",true,true,oa),("sa",true,false,sa)})
        {Show(prefix+"BasicShown",Money(used.Basic));Show(prefix+"Rec",Money(Recognition(prefix,actual,month,isOffice,false).Amount));}
        var prevSelfMin=V("sPrevMin")??Minimum(prev);
        var prevSelfEst=V("sPrevEstimate")??Recognition("sf",false,prev,false,true).Amount;
        var selfSet=Audit.Reconcile(prevSelfMin,prevSelfEst,sa.Amount,V("sPrevOther")??V("sOther",prev));
        var officeMin=V("oPrevMin")??V("oMin",prev);
        var officeEst=V("oPrevEstimate")??Recognition("of",false,prev,true,true).Amount;
        var officeSet=Audit.Reconcile(officeMin,officeEst,oa.Amount,V("oPrevOther")??V("oOther",prev));
        long? officeOld=V("oPrevBefore")??officeSet?.Before;
        long? officeNew=officeMin is long pm&&oa.Amount is long pa?Math.Max(0,pm-pa-(V("oPrevOther")??V("oOther",prev)??0)):null;
        long? officeSettlement=officeOld is long ob&&officeNew is long on?on-ob:null;
        var oAdj=V("oAdj",signed:true)??V("oAdjDetail",signed:true)??0;
        long? sAdj=V("sAdjOverride",signed:true)??selfSet?.Adjustment;
        var self=Audit.Calculate(Minimum(month),sf.Amount,sAdj,V("sOther"),SelfTerm(month),V("sExtra"));
        var official=Audit.Calculate(V("oMin"),of.Amount,oAdj,V("oOther"),V("oTerm"),V("oExtra"));
        long? post=V("oPostRecorded")??official?.AfterSettlement;
        var notice=V("notice");bool provisional=sAdj is null;
        Show("oPost",Money(post));Show("sPost",Money(self?.AfterSettlement)+(self!=null&&provisional?"（暫定）":""));
        Show("oAid",$"期末 {Money(V("oTerm")??0)} ＋ 調整 {Money(V("oExtra")??0)}");Show("sAid",$"期末 {Money(SelfTerm(month)??0)} ＋ 調整 {Money(V("sExtra")??0)}");
        Show("sTotal",Money(self?.Total)+(self!=null&&provisional?"（暫定）":""));
        Show("postDiff",provisional?"精算未確定":Difference(Audit.Difference(self?.AfterSettlement,post)));
        Show("totalDiff",provisional?"精算未確定":Difference(Audit.Difference(self?.Total,notice)));
        long? postDelta=provisional?null:Audit.Difference(self?.AfterSettlement,post);
        long? totalDelta=provisional?null:Audit.Difference(self?.Total,notice);
        bool mismatch=(postDelta.HasValue&&postDelta.Value!=0)||(totalDelta.HasValue&&totalDelta.Value!=0);
        bool match=postDelta==0&&totalDelta==0;
        if(outputs.ContainsKey("overallDiff")){
            resultCircle.Background=mismatch?danger:match?success:pending;
            resultIcon.Text=mismatch?"×":match?"✓":"…";
            resultWord.Text=mismatch?"不一致":match?"一致":"判定保留";
            Show("overallDiff",match?"差額：0 円":totalDelta.HasValue&&postDelta.HasValue&&totalDelta==postDelta?"差額："+Money(totalDelta):"差額（精算後／総額）\n"+Money(postDelta)+" ／ "+Money(totalDelta));
            outputs["overallDiff"].Foreground=mismatch?danger:ink;
        }
        string Formula(string prefix,bool actual,Audit.Recognition r){
            var gross=Fallback(prefix+"Gross",actual?"aGross":"fGross",month);
            var transit=Fallback(prefix+"Transit",actual?"aTransit":"fTransit",month);
            if(V(prefix+"Recognized") is long manual)return "手動入力："+Money(manual);
            if(gross is null||r.Basic is null||r.Amount is null)return "計算式：未確定";
            var insurance=actual?Fallback(prefix+"Insurance","aInsurance",month):V(prefix+"Insurance");
            var parts=$" − {(insurance??0):N0}"+(actual&&(V(prefix+"Expense")??0)!=0?$" − {V(prefix+"Expense"):N0}":"");
            return $"計算式  {gross:N0} − {(transit??0):N0} − {r.Basic:N0}"+parts+" ＝ "+Money(r.Amount);
        }
        var forecastText=Formula("sf",false,sf);
        ShowFormula("forecastFormula","計算式",forecastText.StartsWith("計算式")?forecastText[3..].TrimStart():forecastText);
        Show("actualAmount","実績収入認定額  "+Money(sa.Amount));
        var actualText=Formula("sa",true,sa);
        ShowFormula("actualFormula","計算式",actualText.StartsWith("計算式")?actualText[3..].TrimStart():actualText);
        ShowFormula("settlementFormula","精算式",Money(selfSet?.After)+" − "+Money(selfSet?.Before)+" ＝ "+Money(selfSet?.Adjustment),selfSet?.Adjustment<0);
        Show("sMin",Money(Minimum(month)));Show("sAdj",sAdj is null?"未確定（暫定0円）":Money(sAdj));
        Show("oEstimate",Money(of.Amount));Show("sEstimate",Money(sf.Amount));Show("oBefore",Money(official?.BeforeSettlement));Show("sBefore",Money(self?.BeforeSettlement));
        Show("sAfter",Money(self?.AfterSettlement));Show("oComputed",Money(official?.Total));Show("sComputed",Money(self?.Total));
        Show("oNoticeCheck","役所記載値からの再計算 − 通知額："+Difference(Audit.Difference(official?.Total,notice)));
        Show("forecastRef",$"報告から参照：見込み {M("fGross",prev)} 円 ／ 交通費 {M("fTransit",prev)} 円（上書き入力優先）");
        Show("oNew",Money(officeNew));Show("sNew",Money(selfSet?.After));Show("sOld",Money(selfSet?.Before));Show("oSettlement",Money(officeSettlement));Show("sSettlement",Money(selfSet?.Adjustment));
        Show("settlementNote",$"変更後 − 変更前：役所 {Money(officeNew)} − {Money(officeOld)} ／ 自分 {Money(selfSet?.After)} − {Money(selfSet?.Before)}");
        var profile=Profile(month);
        if(V("sMinOverride") is long overrideMin)Show("minFormula","最低生活費：手動上書き "+Money(overrideMin));
        else if(profile is not null)Show("minFormula",$"第1類 {profile.First:N0} ＋ 第2類 {profile.Second:N0} ＋ 特例 {profile.Special:N0} ＋ 経過 {profile.Transitional:N0} ＋ 冬季 {profile.Winter:N0} ＋ 住宅 {profile.Rent:N0} ＝ {Money(profile.Minimum)}");
        else if(VerifiedProfileEnabled)Show("minFormula","対象外の月・世帯条件、または設定未入力。最低生活費は未確定です。手入力モードまたは当月の上書きを使用してください。");
        else Show("minFormula",$"第1類 {S("first")} ＋ 第2類 {S("second")} ＋ 住宅 {S("rent")} ＋ 特例等 {S("special")} ＋ 冬季 {M("winter")} ＝ {Money(Minimum(month))}");
        Show("profileTerm",profile is not null?$"⑦ 期末一時扶助：基準 {Money(profile.Term)} ／ 適用 {Money(SelfTerm(month))}（手入力優先）":"⑦ 期末一時扶助：手入力額を使用");
        return $"最低生活費 {Money(Minimum(month))}; 見込み {Money(sf.Amount)}; 精算 {Money(sAdj)}; 精算前 {Money(self?.BeforeSettlement)}; 精算後 {Money(self?.AfterSettlement)}; 総額 {Money(self?.Total)}; 役所通知 {Money(notice)}";
    }
    private void Refresh()
    {
        if(tab!=1)return;
        try{Calculate();if(lastError!="")status.Text="入力エラーを解消しました";lastError="";}
        catch(FormatException){lastError="数値の形式を確認してください";status.Text=lastError;ResetVerdict();}
        catch(OverflowException){lastError="数値が大きすぎます";status.Text=lastError;ResetVerdict();}
    }
    private void ResetVerdict(){foreach(var t in outputs.Values){t.Text="確認中";t.Foreground=muted;}resultCircle.Background=pending;resultIcon.Text="…";resultWord.Text="判定保留";}
    // Latest confirmed forecast reference, scoped to this page only.
    private FrameworkElement ReportIcon(string kind,double size=16)
    {
        string data=kind switch{
            "document"=>"M 4,2 L 15,2 Q 17,2 17,4 L 17,17 Q 17,19 15,19 L 4,19 Q 2,19 2,17 L 2,4 Q 2,2 4,2 M 5,6 L 14,6 M 5,10 L 14,10 M 5,14 L 11,14",
            "person"=>"M 10,2 A 3,3 0 1 1 9.99,2 M 3,18 L 3,15 Q 3,10 10,10 Q 17,10 17,15 L 17,18 Z",
            "calendar"=>"M 3,4 L 17,4 L 17,18 L 3,18 Z M 6,2 L 6,7 M 14,2 L 14,7 M 3,9 L 17,9",
            "check"=>"M 10,2 A 8,8 0 1 1 9.99,2 M 6,10 L 9,13 L 14,7",
            "edit"=>"M 3,17 L 4,12 L 13,3 L 17,7 L 8,16 Z M 11,5 L 15,9",
            "copy"=>"M 6,6 L 17,6 L 17,19 L 6,19 Z M 3,14 L 2,14 L 2,2 L 13,2 L 13,4",
            _=>"M 4,2 L 14,2 L 17,5 L 17,18 L 4,18 Z M 7,7 L 14,7 M 7,11 L 14,11 M 7,15 L 12,15"
        };
        return new System.Windows.Controls.Viewbox{Width=size,Height=size,Margin=new(0,0,9,0),VerticalAlignment=VerticalAlignment.Center,
            Child=new System.Windows.Shapes.Path{Data=Geometry.Parse(data),Stroke=ink,StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Stretch=Stretch.Uniform}};
    }
    private void BuildReportHeader(bool forecast)
    {
        var filters=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var choices=new List<(int Year,int Range,string Text)>();
        int year=(forecast?forecastDisplayYear:actualDisplayYear)??month.Year;
        foreach(int y in Enumerable.Range(Math.Min(1901,year),Math.Max(2199,year)-Math.Min(1901,year)+1).Reverse()){
            choices.Add((y,0,$"{y}年 ～ {y+1}年"));choices.Add((y,1,$"{y}年"));
        }
        var selected=choices.FindIndex(x=>x.Year==year&&x.Range==(forecast?forecastDisplayRange:actualDisplayRange));
        ComboBox Filter(string id,double width,IEnumerable<string> values,int index)
        {
            var box=new ComboBox{Width=width,Height=25,MinHeight=25,FontSize=12,ItemsSource=values,SelectedIndex=index,
                Style=(Style)FindResource("ForecastYearSelector"),Background=white,BorderBrush=line,BorderThickness=new(1),VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetAutomationId(box,id);return box;
        }
        var years=Filter(forecast?"forecastYearFilter":"actualYearFilter",136,choices.Select(x=>x.Text).ToArray(),selected);
        years.SelectionChanged+=(_,_)=>{if(building||years.SelectedIndex<0)return;var option=choices[years.SelectedIndex];if(forecast){forecastDisplayYear=option.Year;forecastDisplayRange=option.Range;}else{actualDisplayYear=option.Year;actualDisplayRange=option.Range;}scrollPositions.Remove(SelectedTab);Render();};
        filters.Children.Add(T("表示年度",11,false,muted));years.Margin=new(8,0,18,0);filters.Children.Add(years);
        filters.Children.Add(T("表示",11,false,muted));
        var states=Filter(forecast?"forecastStatusFilter":"actualStatusFilter",128,new[]{"すべての報告","報告予定","報告済み"},forecast?reportFilter:actualReportFilter);
        states.Margin=new(8,0,0,0);states.SelectionChanged+=(_,_)=>{if(building||states.SelectedIndex<0)return;if(forecast)reportFilter=states.SelectedIndex;else actualReportFilter=states.SelectedIndex;scrollPositions.Remove(SelectedTab);Render();};
        filters.Children.Add(states);DockPanel.SetDock(filters,Dock.Right);forecastHeader.Children.Add(filters);
        var heading=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var headingIcon=ReportIcon("document",18);headingIcon.Margin=new(0,0,17,0);heading.Children.Add(headingIcon);
        var words=new StackPanel();
        var reportTitle=T(forecast?"見込み報告一覧":"給与明細報告一覧",19,true);
        AutomationProperties.SetAutomationId(reportTitle,"reportListTitle");
        words.Children.Add(reportTitle);
        var reportDescription=T(forecast?"給与見込みの報告予定と報告済みの一覧です。":"給与明細の報告予定と報告済みの一覧です。",11,false,muted);
        reportDescription.Margin=new(0,10,0,0);
        AutomationProperties.SetAutomationId(reportDescription,"reportListDescription");
        words.Children.Add(reportDescription);
        if(!forecast)
        {
            var guide=T("提出目安：毎月10日まで",12,true);
            AutomationProperties.SetAutomationId(guide,"actualListDueGuide");
            guide.Margin=new(0,12,0,0);words.Children.Add(guide);
        }
        heading.Children.Add(words);forecastHeader.Children.Add(heading);
    }
    private void ForecastWorkerLine()
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        row.Children.Add(ReportIcon("person",15));
        var workerLabel=T("担当ケースワーカー："+(S("worker")==""?"未設定":S("worker")),13,true);
        AutomationProperties.SetAutomationId(workerLabel,"reportListWorker");
        row.Children.Add(workerLabel);
        string updated=File.Exists(store.PathName)?File.GetLastWriteTime(store.PathName).ToString("yyyy/MM/dd HH:mm"):"未保存";
        var stamp=new Border{Background=B("#F4F4F5"),CornerRadius=new(8),Margin=new(16,0,0,0),Padding=new(8,1,8,1),
            Child=T("最終更新："+updated,10,false,muted),VerticalAlignment=VerticalAlignment.Center};
        row.Children.Add(stamp);page.Children.Add(SectionBox(row,new(0,0,0,22),new(12,16,12,16)));
    }
    private void Tasks()
    {
        if(sub!=0){ForecastWorkerLine();ReportList(sub==1);return;}
        var taskGuide=Card("",true);taskGuide.Children.Add(T(YM(month)+"の報告予定・提出状況",14,false,muted));
        string due=ReportDue(month,true);
        var dueText=T("報告の目安日："+due,14,true);
        AutomationProperties.SetAutomationId(dueText,"reportDueGuide");
        dueText.Margin=new(0,8,0,0);taskGuide.Children.Add(dueText);
        var worker=Card("担当ケースワーカー");SettingField(worker,"現在の担当者（変更まで保存）","worker",false);
        foreach(bool forecast in new[]{false,true})
        {
            string p=forecast?"f":"a";var work=month.AddMonths(forecast?-1:-2);var pay=month.AddMonths(forecast?0:-1);
            var c=Card(forecast?"給与見込み報告":"給与明細提出");
            c.Children.Add(T($"{YM(work)}勤務分（{Pay(pay)}） → {YM(month.AddMonths(1))}支給",16,true));
            var guide=T((forecast?"報告目安：":"提出目安：")+ReportDue(month,forecast),13,false,muted);
            AutomationProperties.SetAutomationId(guide,p+"DueGuide");
            guide.Margin=new(0,8,0,4);c.Children.Add(guide);
            var ck=new CheckBox{Content="報告完了",IsChecked=M(p+"Done")=="1",Margin=new(0,12,0,12)};
            AutomationProperties.SetAutomationId(ck,p+"Done");ck.Checked+=(_,_)=>{store.Set(Key(month),p+"Done","1",(forecast?"給与見込み":"給与明細")+"：報告完了");if(M(p+"Worker")=="")store.Set(Key(month),p+"Worker",S("worker"),(forecast?"給与見込み":"給与明細")+"：報告時の担当者");Changed();};ck.Unchecked+=(_,_)=>{store.Set(Key(month),p+"Done","0",(forecast?"給与見込み":"給与明細")+"：報告完了");Changed();};c.Children.Add(ck);
            var g=GridCols(1,1);var l=new StackPanel{Margin=new(0,0,12,0)};var r=new StackPanel{Margin=new(12,0,0,0)};
            MonthField(l,"実際の報告日",p+"Date",false);MonthField(r,"報告時の担当者（任意）",p+"Worker",false);
            MonthField(l,forecast?"見込み給与額":"実際給与総額",p+"Gross");MonthField(r,"交通費",p+"Transit");
            MonthField(l,"通勤回数",p+"Trips");if(!forecast)MonthField(r,"雇用保険料等",p+"Insurance");
            Put(g,l,0);Put(g,r,1);c.Children.Add(g);MonthField(c,"備考",p+"Memo",false);
        }
        var next=Card("来月にやること");var nm=month.AddMonths(1);
        next.Children.Add(T($"給与明細提出：{YM(nm.AddMonths(-2))}勤務分（{Pay(nm.AddMonths(-1))}）　目安日 {ReportDue(nm,false)}"));
        next.Children.Add(T($"給与見込み報告：{YM(nm.AddMonths(-1))}勤務分（{Pay(nm)}）　目安日 {ReportDue(nm,true)}"));
        next.Children.Add(Btn("来月にやることを確認","nextPlan",()=>Move(1)));
    }
    private void ReportList(bool forecast)
    {
        string p=forecast?"f":"a";var dates=new List<DateOnly>();
        int viewYear=(forecast?forecastDisplayYear:actualDisplayYear)??month.Year;
        int range=forecast?forecastDisplayRange:actualDisplayRange;
        int stateFilter=forecast?reportFilter:actualReportFilter;
        int monthsToShow=range==0?24:12;
        for(int i=0;i<monthsToShow;i++){var d=new DateOnly(viewYear,1,1).AddMonths(i);if((forecast?new[]{"Date","Gross","Done","Memo","Trips","Transit","Worker"}:new[]{"Date","Gross","Done","Memo","Trips","Transit","Worker","Insurance"}).Any(f=>M(p+f,d)!=""))dates.Add(d);}
        bool Within(DateOnly d)=>d.Year==viewYear||(range==0&&d.Year==viewYear+1);
        var next=month.AddMonths(1);if(Within(month)&&!dates.Contains(month))dates.Add(month);if(Within(next)&&!dates.Contains(next))dates.Add(next);
        var widths=forecast?forecastColumnWidths:actualColumnWidths;
        var grids=new List<Grid>();
        Grid ReportColumns()
        {
            var g=GridCols(widths);grids.Add(g);return g;
        }
        // One shared set of star proportions for every row and both section headers.
        // Moving a divider reallocates only the two neighbouring columns.
        void AddDivider(Grid header,int index,string group)
        {
            var thumb=new System.Windows.Controls.Primitives.Thumb{
                Width=10,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Stretch,
                Margin=new(0,0,-5,0),Cursor=System.Windows.Input.Cursors.SizeWE,Focusable=false
            };
            AutomationProperties.SetAutomationId(thumb,"reportResize-"+p+"-"+group+"-"+index);
            AutomationProperties.SetName(thumb,"列幅を調整 "+(index+1));
            thumb.ToolTip="左右にドラッグして列幅を調整";
            var hit=new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty,Brushes.Transparent);
            var rule=new FrameworkElementFactory(typeof(Border));
            rule.SetValue(Border.BackgroundProperty,line);
            rule.SetValue(FrameworkElement.WidthProperty,1d);
            rule.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            hit.AppendChild(rule);
            thumb.Template=new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)){VisualTree=hit};
            double startX=0,startLeft=0,startRight=0,startWeight=0;
            thumb.DragStarted+=(_,_)=>{
                startX=System.Windows.Input.Mouse.GetPosition(page).X;
                startLeft=header.ColumnDefinitions[index].ActualWidth;
                startRight=header.ColumnDefinitions[index+1].ActualWidth;
                startWeight=widths[index]+widths[index+1];
            };
            thumb.DragDelta+=(_,_)=>{
                double total=startLeft+startRight;if(total<=0)return;
                double delta=System.Windows.Input.Mouse.GetPosition(page).X-startX;
                // Do not shrink a column beyond a usable minimum, or force an
                // already narrow window to expand. The operation column is fixed.
                double minLeft=Math.Min(startLeft,index==0?75:44);
                double minRight=Math.Min(startRight,44);
                double left=Math.Clamp(startLeft+delta,minLeft,total-minRight);
                widths[index]=startWeight*left/total;
                widths[index+1]=startWeight-widths[index];
                foreach(var g in grids){
                    g.ColumnDefinitions[index].Width=new GridLength(widths[index],GridUnitType.Star);
                    g.ColumnDefinitions[index+1].Width=new GridLength(widths[index+1],GridUnitType.Star);
                }
            };
            Panel.SetZIndex(thumb,10);Put(header,thumb,index);
        }
        foreach(bool done in new[]{false,true})
        {
            if(stateFilter==1&&done||stateFilter==2&&!done)continue;
            var items=dates.Where(d=>(M(p+"Done",d)=="1")==done).OrderByDescending(d=>done?d:DateOnly.MaxValue.AddDays(-d.DayNumber)).ToList();
            var card=new StackPanel();
            {
                page.Children.Add(SectionBox(card,new(0,0,0,22),new(10,16,10,16)));
                var heading=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,12)};
                heading.Children.Add(ReportIcon(done?"check":"calendar",16));
                var sectionLabel=T((done?"報告済み":"今後の報告予定")+$"（{items.Count}件）",15,true);
                AutomationProperties.SetAutomationId(sectionLabel,"reportSection-"+p+"-"+(done?"done":"plan"));
                heading.Children.Add(sectionLabel);
                card.Children.Add(heading);
            }
            string group=done?"done":"plan";
            var header=ReportColumns();header.MinHeight=19;int col=0;
            foreach(var label in new[]{"状況",done?"報告日":"目安日","勤務対象年月","何月末給料分",forecast?"見込み額":"給与額","保護費反映月","通勤回数・交通費","担当者","操作"})
            {
                var heading=T(label=="操作"?"":label,11,false,muted);
                heading.Margin=new(col==0?14:6,0,3,0);
                heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;heading.ToolTip=label;
                AutomationProperties.SetAutomationId(heading,"reportHead-"+p+"-"+group+"-"+col);
                Put(header,heading,col++);
            }
            for(int i=0;i<7;i++)AddDivider(header,i,group);
            header.Margin=new(0,0,0,6);card.Children.Add(header);
            foreach(var d in items)
            {
                var row=ReportColumns();row.Margin=new(0);row.MinHeight=32;
                var state=new StackPanel{Orientation=Orientation.Horizontal};
                var badge=new Border{Width=done?11:8,Height=done?11:8,CornerRadius=new(8),Background=done?success:B("#F59E0B"),Margin=new(14,0,5,0),VerticalAlignment=VerticalAlignment.Center};
                if(done)badge.Child=new TextBlock{Text="✓",Foreground=white,FontSize=8,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                state.Children.Add(badge);state.Children.Add(T(done?"報告済み":"報告予定",11,true));
                Put(row,state,0);
                string actualDate=M(p+"Date",d);
                string dueDate=ReportDue(d,forecast);
                string date=done?(actualDate==""?"未入力":actualDate):dueDate;
                void Cell(string value,int column,int size,bool bold=false){var t=T(value,size,bold);t.Margin=new(6,0,3,0);t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;t.ToolTip=value;AutomationProperties.SetAutomationId(t,"reportCell-"+p+"-"+Key(d)+"-"+column);Put(row,t,column);}
                Cell(date,1,12);
                Cell(YM(d.AddMonths(forecast?-1:-2))+"勤務分",2,12,true);
                Cell(Pay(d.AddMonths(forecast?0:-1)),3,12);
                string amount;try{amount=Money(N(M(p+"Gross",d)));}catch(FormatException){amount="入力確認";}
                if(M(p+"Gross",d)=="")amount="未定";
                Cell(amount,4,13,true);
                Cell(YM(d.AddMonths(1))+"支給分",5,12);
                var trips=M(p+"Trips",d);var transit=M(p+"Transit",d);
                string shownTransit=transit;if(long.TryParse(transit,out long parsedTransit))shownTransit=parsedTransit.ToString("N0");
                Cell((trips==""?"未定":trips+"回")+(transit==""?"":"（"+shownTransit+"円）"),6,12);
                var workerName=M(p+"Worker",d);
                Cell(workerName==""?"未設定":workerName,7,12);
                void Edit(){if(Save()){if(month!=d){scrollPositions.Clear();historyPage=0;}else scrollPositions[SelectedTab]=scroll.VerticalOffset;month=d;sub=0;scrollPositions.Remove(SelectedTab);Render();}}
                {
                    var edit=Btn("⋯","edit"+p+Key(d),()=>{});
                    edit.BorderThickness=new(0);edit.BorderBrush=Brushes.Transparent;edit.Background=white;
                    edit.Padding=new(0);edit.Margin=new(0);edit.MinHeight=18;
                    ((TextBlock)edit.Content).FontSize=14;AutomationProperties.SetName(edit,"操作");edit.ToolTip="操作";
                    var menu=new ContextMenu{Style=(Style)FindResource("ForecastRowMenu"),Width=100,Background=white,BorderBrush=line,BorderThickness=new(1),Padding=new(3),PlacementTarget=edit,Placement=System.Windows.Controls.Primitives.PlacementMode.Relative};
                    string detail=$"勤務対象年月：{YM(d.AddMonths(forecast?-1:-2))}勤務分\n給与：{Pay(d.AddMonths(forecast?0:-1))}\n保護費反映月：{YM(d.AddMonths(1))}支給分\n目安日：{dueDate}\n実際の報告日：{(actualDate==""?"未入力":actualDate)}\n{(forecast?"見込み額":"給与額")}：{amount}\n通勤回数：{trips}\n交通費：{shownTransit}\n担当者：{workerName}\n備考：{M(p+"Memo",d)}";
                    if(!forecast)detail+="\n雇用保険料等："+M("aInsurance",d);
                    void Item(string title,string icon,Action action){
                        var item=new MenuItem{Style=(Style)FindResource("ForecastRowMenuItem"),FontSize=12,Padding=new(4,2,4,2),Header=title,Icon=ReportIcon(icon,12)};
                        item.Click+=(_,_)=>action();menu.Items.Add(item);
                    }
                    Item("編集","edit",Edit);
                    Item("詳細を見る","document",()=>MessageBox.Show(this,detail,forecast?"見込み報告の詳細":"給与明細報告の詳細",MessageBoxButton.OK,MessageBoxImage.Information));
                    Item("コピー","copy",()=>{try{Clipboard.SetText(detail);}catch(Exception ex){MessageBox.Show(this,ex.Message,"コピーできませんでした");}});
                    edit.ContextMenu=menu;edit.Click+=(_,_)=>{menu.HorizontalOffset=edit.ActualWidth-menu.Width;menu.VerticalOffset=edit.ActualHeight;menu.IsOpen=true;};Put(row,edit,8);
                }
                card.Children.Add(row);
            }
            if(items.Count==0)card.Children.Add(T("記録はありません",14,false,muted));
        }
    }
    private void History()
    {
        var c=Card("");
        // Keep legacy source access, but never instantiate the entire history as UI.
        var original=Path.Combine(store.Folder,"LegacyOriginals","history-"+Key(month)+".txt");
        if(File.Exists(original))
            c.Children.Add(Btn("旧版の履歴原本を開く","openLegacyHistory",()=>{
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(original){UseShellExecute=true});}
                catch(Exception ex){MessageBox.Show(ex.Message,"履歴を開けませんでした");}
            }));
        string key=Key(month);
        int count=store.HistoryCount(key);
        int pages=Math.Max(1,(count-1)/HistoryPageSize+1);
        historyPage=Math.Clamp(historyPage,0,pages-1);
        int skip=historyPage*HistoryPageSize;
        var records=store.HistoryPreviews(key,skip,HistoryPageSize);
        void Pager(string suffix)
        {
            var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,4,0,8)};
            var newer=Btn("‹ 新しい履歴","historyNewer"+suffix,()=>{historyPage--;Render();});
            newer.IsEnabled=historyPage>0;row.Children.Add(newer);
            var label=T(count==0?"全0件":$"全{count:N0}件 ・ {skip+1:N0}～{skip+records.Count:N0}件（{historyPage+1}/{pages}ページ）",12,false,muted);
            AutomationProperties.SetAutomationId(label,"historyPageInfo"+suffix);
            label.Margin=new(4,0,10,0);row.Children.Add(label);
            var older=Btn("古い履歴 ›","historyOlder"+suffix,()=>{historyPage++;Render();});
            older.IsEnabled=historyPage+1<pages;row.Children.Add(older);
            c.Children.Add(row);
        }
        Pager("");
        RenderHistoryRecords(c,records);
        if(pages>1)Pager("Bottom");
    }
    private void RenderHistoryRecords(StackPanel c,IEnumerable<HistoryPreview> records)
    {
        var list=new StackPanel{Tag="historyRecords"};
        string key=Key(month);
        foreach(var entry in records)
        {
            var row=new DockPanel{Margin=new(0,8,0,8)};
            var detail=Btn("詳細","historyDetail"+entry.Id,()=>{try{ShowHistoryDetail(key,entry);}catch(Exception ex){MessageBox.Show(this,ex.Message,"履歴を開けませんでした");}});
            detail.VerticalAlignment=VerticalAlignment.Center;
            DockPanel.SetDock(detail,Dock.Right);row.Children.Add(detail);
            var body=new StackPanel();
            body.Children.Add(T(entry.Timestamp,12,false,muted));
            // Each row is limited independently, even if an imported record contains
            // thousands of lines. No hidden full-text visual or automation name.
            string preview=entry.Description.Replace("\r\n"," ").Replace('\r',' ').Replace('\n',' ');
            if(entry.Length>Store.HistoryPreviewLimit)preview+="…";
            var description=T(preview);
            description.TextWrapping=TextWrapping.NoWrap;
            description.TextTrimming=TextTrimming.CharacterEllipsis;
            AutomationProperties.SetName(description,preview);
            body.Children.Add(description);
            row.Children.Add(body);list.Children.Add(row);

        }
        if(list.Children.Count==0)list.Children.Add(T("この月の履歴はありません"));
        c.Children.Add(list);
    }
    private void ShowHistoryDetail(string key,HistoryPreview entry)
    {
        var dialog=new Window{Owner=this,Title="履歴の詳細",Width=Math.Min(820,ActualWidth-30),
            Height=Math.Min(600,ActualHeight-30),MinWidth=420,MinHeight=300,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=white,
            FontFamily=FontFamily,FontSize=14};
        var root=new DockPanel{Margin=new(16)};
        var header=T(entry.Timestamp,13,true);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Margin=new(0,10,0,0)};
        var close=Btn("閉じる","historyDetailClose",()=>dialog.Close());
        DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
        var bar=new StackPanel{Orientation=Orientation.Horizontal};
        footer.Children.Add(bar);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var detail=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            Margin=new(0,8,0,0)};
        AutomationProperties.SetAutomationId(detail,"historyDetailText");
        root.Children.Add(detail);
        int part=0,parts=Math.Max(1,(entry.Length-1)/Store.HistoryDetailLimit+1);
        var label=T("",12,false,muted);
        AutomationProperties.SetAutomationId(label,"historyDetailInfo");
        label.Margin=new(6,0,12,0);
        Button prev=null!,next=null!;
        void LoadPart()
        {
            try{
                detail.Text=store.HistoryDetail(entry.Id,key,part*Store.HistoryDetailLimit);
                detail.ScrollToHome();
                label.Text=$"{part+1:N0}/{parts:N0}ページ";
                prev.IsEnabled=part>0;next.IsEnabled=part+1<parts;
            }catch(Exception ex){MessageBox.Show(dialog,ex.Message,"履歴を開けませんでした");dialog.Close();}
        }
        prev=Btn("‹ 前の部分","historyDetailPrev",()=>{part--;LoadPart();});
        next=Btn("次の部分 ›","historyDetailNext",()=>{part++;LoadPart();});
        bar.Children.Add(prev);bar.Children.Add(label);bar.Children.Add(next);
        dialog.Content=root;
        // Read the first bounded page before showing the modal window.
        detail.Text=store.HistoryDetail(entry.Id,key,0);
        label.Text=$"1/{parts:N0}ページ";
        prev.IsEnabled=false;next.IsEnabled=parts>1;
        dialog.ShowDialog();
    }
    private void Settings()
    {
        var c=Card("基本設定");SettingField(c,"市区町村","city",false);SettingField(c,"世帯人数","count");SettingField(c,"年齢","age");SettingField(c,"住宅扶助","rent");
        var b=Card("基準額");
        var rateMode=new CheckBox{Content="確認済み基準を使用（令和8年10月・単身20～64歳・3級地-1・冬季Ⅵ区）",IsChecked=VerifiedProfileEnabled,Margin=new(0,4,0,8)};
        AutomationProperties.SetAutomationId(rateMode,"verifiedProfile");
        rateMode.Checked+=(_,_)=>{if(!building){store.SetRateInput(Key(month),"verifiedProfile","1","自動基準モード");Changed();}};
        rateMode.Unchecked+=(_,_)=>{if(!building){store.SetRateInput(Key(month),"verifiedProfile","0","自動基準モード");Changed();}};
        b.Children.Add(rateMode);
        b.Children.Add(T("対象期間：2026年10月～2027年9月。通常の居宅単身世帯のみ。個別の加算・日割・例外は別途確認。住宅扶助は設定の実認定額を使用します。",13,false,muted));
        b.Children.Add(T("対象条件と級地・冬季区分を確認して有効にしてください。対象外の月は未確定とします。元の手入力値は保持され、チェックを外すと従来の計算に戻ります。",13,false,muted));
        b.Children.Add(T("以下は手入力モードの基準額（自動基準では使用しません）。",13,true));
        SettingField(b,"第1類","first");SettingField(b,"第2類","second");SettingField(b,"特例等の固定加算","special");MonthField(b,"対象月の冬季加算","winter");
        var f=Card("保存先");var folderText=T(store.Folder,13,false,muted);folderText.TextWrapping=TextWrapping.Wrap;AutomationProperties.SetAutomationId(folderText,"storagePath");storagePathText=folderText;f.Children.Add(folderText);
        f.Children.Add(T("移行・復元は別の新規フォルダーに作成します。元のデータは変更しません。",13,false,muted));
        var actions=new WrapPanel{Margin=new(0,6,0,0)};
        actions.Children.Add(Btn("保存先を変更","changeStorage",()=>StorageAction("copy")));
        actions.Children.Add(Btn("既存の保存先を開く","openStorage",()=>StorageAction("open")));
        actions.Children.Add(Btn("旧版データを取り込む","importStorage",()=>StorageAction("import")));
        actions.Children.Add(Btn("バックアップから復元","restoreStorage",()=>StorageAction("restore")));
        actions.Children.Add(Btn("旧版の月別バックアップから復元","restoreLegacyMonth",()=>StorageAction("restoreMonth")));
        f.Children.Add(actions);
    }
    private string? ChooseFolder(string caption)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title=caption,Multiselect=false};
        if(Directory.Exists(store.Folder))dialog.InitialDirectory=store.Folder;
        return dialog.ShowDialog(this)==true?dialog.FolderName:null;
    }
    private void StorageAction(string action)
    {
        // A modal file dialog has a nested dispatcher loop: stop autosave
        // before selecting a folder so the selected backup cannot rotate.
        timer.Stop();storageTimer.Stop();
        try
        {
            if(action!="open")RefreshStorageLocation();
            else {try{RefreshStorageLocation();}catch(IOException){}}
            if(action=="restore"&&dirty)
            {
                MessageBox.Show(this,"未保存の変更があります。復元は中止しました。保存すると復元対象のバックアップも更新されます。","復元前の確認",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            string? source=action is "import" or "open"?ChooseFolder(action=="import"?"旧版の保存フォルダーを選択":"新版の保存フォルダーを選択"):store.Folder;
            if(source is null)return;
            if(action=="restoreMonth")
            {
                var picker=new Microsoft.Win32.OpenFileDialog{Title=YM(month)+"分の旧版バックアップを選択",Filter="旧版バックアップ (*.dat)|*.dat",CheckFileExists=true,Multiselect=false};
                var archived=Path.Combine(store.Folder,"LegacyOriginals","Backup");
                if(Directory.Exists(archived))picker.InitialDirectory=archived;
                if(picker.ShowDialog(this)!=true)return;
                source=picker.FileName;
            }
            if(action=="open"&&Path.GetFullPath(source).Equals(Path.GetFullPath(store.Folder),StringComparison.OrdinalIgnoreCase))return;
            string destination=source;
            if(action!="open")
            {
                string? parent=ChooseFolder("新しい保存フォルダーを作成する場所を選択");
                if(parent is null)return;
                if(action=="copy"&&Store.HasStore(parent)){action="open";destination=parent;}
                else destination=Path.Combine(parent,"WelfareAudit-"+(action=="import"?"Import":action is "restore" or "restoreMonth"?"Restore":"Data")+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")[..6]);
            }
            string operation=action=="import"?"旧版データの取り込み":action=="restore"?"直前の保存バックアップからの復元":action=="restoreMonth"?YM(month)+"分の旧版バックアップからの復元":action=="copy"?"現在のデータを新しい保存先へコピー":"既存の保存データを開く";
            string note=action=="restoreMonth"?"\n対象月の検算・前月の報告を復元し、新版独自の関連上書き項目は解除します。他の月の入力・履歴は保持しますが、後続月の自動参照額が変わる場合があります。":action=="restore"?"\n復元時点より後の変更は復元先に反映されません。":action=="import"?"\n旧版の計算基準を再現する移行候補です。移行報告の警告と金額を確認してください。":"";
            if(MessageBox.Show(this,operation+"\n\n保存先："+destination+"\n\n現在のデータを残したまま保存先を切り替えます。"+note+"\n実行しますか？","保存先の確認",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            timer.Stop();
            if(!Save())return;
            // Save() is a no-op for clean data. Copy handles a never-saved store.
            switch(action)
            {
                case "copy":store.CopyToNewFolder(destination);break;
                case "import":LegacyImport.CreateCandidate(source,destination);break;
                case "restore":Store.RestoreBackupCandidate(source,destination);break;
                case "restoreMonth":LegacyImport.RestoreMonthCandidate(store,source,Key(month),destination);break;
                case "open":if(!Store.HasStore(destination))throw new IOException("新版の保存ファイルが見つかりません。");break;
                default:throw new InvalidOperationException("未対応の操作です。");
            }
            var next=normalStartup?Store.OpenForNormalUse(destination,locationPreference!):new Store(destination);
            if(locationPreference is not null&&(!File.Exists(locationPreference)||File.ReadAllText(locationPreference).Trim()!=next.Folder))Store.RememberFolder(locationPreference,next.Folder);
            store=next;dirty=false;draftOwned=false;lastError="";scrollPositions.Clear();historyPage=0;
            Render();
            status.Text="保存先を切り替えました";
            savedMessage.Text="保存先："+store.Folder;savedMessage.Foreground=muted;
            if(action=="import")MessageBox.Show(this,"移行候補を開きました。元のファイルは保全されています。\n移行報告：\n"+Path.Combine(next.Folder,"migration-report.json"),"取り込み完了",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"保存先を変更できませんでした",MessageBoxButton.OK,MessageBoxImage.Error);}
        finally{storageTimer.Start();if(dirty)timer.Start();}
    }
    private void ShowStorageTrackingError(Exception ex)
    {
        storageTrackingError="保存先の確認が必要："+ex.Message;
        status.Text=storageTrackingError;
    }
    private void RefreshStorageLocation()
    {
        store.RefreshFolder();
        if(locationPreference is not null&&File.Exists(store.PathName)&&
            ((normalStartup&&!File.Exists(locationPreference))||
            (File.Exists(locationPreference)&&!File.ReadAllText(locationPreference).Trim().Equals(store.Folder,StringComparison.Ordinal))))
            Store.RememberFolder(locationPreference,store.Folder);
        if(storagePathText is not null&&storagePathText.Text!=store.Folder)storagePathText.Text=store.Folder;
        if(savedMessage.Text.StartsWith("保存先：",StringComparison.Ordinal))savedMessage.Text="保存先："+store.Folder;
        if(storageTrackingError is not null&&status.Text==storageTrackingError)status.Text="保存先を確認しました";
        storageTrackingError=null;
    }
    private bool Save(bool continueEdit=false)
    {
        try
        {
            try
            {
                RefreshStorageLocation();
            }
            catch(IOException ex) when(!dirty&&store.State.PendingEdit is null)
            {
                // No unsaved data: allow navigation, closing and direct selection
                // of an existing folder, but never create an empty replacement.
                ShowStorageTrackingError(ex);return true;
            }
            if(!dirty&&store.State.PendingEdit is null)return true;
            if(!dirty&&continueEdit&&draftOwned)return true;
            store.PreserveRecordedRates();
            var oldDraft=store.State.PendingEdit;
            int historyBefore=store.State.History.Count;
            var changes=store.PendingChanges();
            bool merge=oldDraft is not null&&draftOwned&&oldDraft.Month==Key(month);
            string? baseline=store.LastCalculationSummary(Key(month));
            if(oldDraft is not null&&!merge)
            {
                store.State.History.Add(oldDraft);
                if(oldDraft.Month==Key(month)&&oldDraft.CalculationSummary is not null)baseline=oldDraft.CalculationSummary;
            }
            if(merge)
            {
                var grouped=new Dictionary<(string,string,string),HistoryChange>();
                foreach(var c in oldDraft!.Changes??new List<HistoryChange>())grouped[(c.Scope,c.Month,c.Field)]=c;
                foreach(var c in changes)
                {
                    var key=(c.Scope,c.Month,c.Field);
                    if(grouped.TryGetValue(key,out var prior))
                        grouped[key]=c with{Before=prior.Before};
                    else grouped[key]=c;
                }
                changes=grouped.Values.Where(c=>c.Before!=c.After).ToList();
            }
            HistoryItem? entry=null;
            if(changes.Count>0)
            {
                string summary;try{summary=Calculate();}catch(FormatException){summary="入力値の確認が必要（未確定）";}catch(OverflowException){summary="金額範囲の確認が必要（未確定）";}
                string? newSummary=summary==baseline?null:summary;
                static string Display(string value)=>value.Length==0?"（未入力）":value;
                string description=string.Join("\n",changes.Select(c=>$"{c.Scope} {c.Label}：{Display(c.Before)} → {Display(c.After)}"));
                if(newSummary is not null)description+="\n計算結果："+newSummary;
                entry=new HistoryItem(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),Key(month),description){Changes=changes,CalculationSummary=newSummary};
            }
            store.State.PendingEdit=continueEdit?entry:null;
            if(!continueEdit&&entry is not null)store.State.History.Add(entry);
            try{store.Save();}catch{
                store.State.PendingEdit=oldDraft;
                if(store.State.History.Count>historyBefore)store.State.History.RemoveRange(historyBefore,store.State.History.Count-historyBefore);
                throw;
            }
            draftOwned=continueEdit&&entry is not null;
            if(normalStartup&&locationPreference is not null&&!File.Exists(locationPreference))Store.RememberFolder(locationPreference,store.Folder);
            dirty=false;status.Text=lastError==""?"保存済み":"保存済み · "+lastError;savedMessage.Text="✓  保存しました  ·  "+YM(month)+"分のデータを保存しました。";savedMessage.Foreground=success;toastDetail.Text=YM(month)+"分のデータを保存しました。";toast.Visibility=Visibility.Visible;toastTimer.Stop();toastTimer.Start();return true;
        }
        catch(Exception ex){status.Text="保存失敗： "+ex.Message;return false;}
    }
}
