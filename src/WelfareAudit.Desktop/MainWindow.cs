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
    private readonly Store store;
    private readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromMilliseconds(650)};
    private readonly StackPanel page=new();
    private readonly ScrollViewer scroll=new();
    private readonly TextBlock title=new(), status=new();
    private readonly List<Button> nav=new();
    private readonly Dictionary<string,TextBlock> outputs=new();
    private DateOnly month;
    private int tab=1, sub=0;
    private bool dirty,building;
    private string lastError="";
    private readonly Brush ink=B("#18181B"), muted=B("#62626B"), line=B("#E4E4E7"), white=B("#FFFFFF");
    private static Brush B(string color)=>(Brush)new BrushConverter().ConvertFromString(color)!;
    private static string Key(DateOnly d)=>d.ToString("yyyy-MM",CultureInfo.InvariantCulture);
    private static string YM(DateOnly d)=>$"{d.Year}年{d.Month}月";
    private static string Pay(DateOnly d)=>$"{d.Year}年{d.Month}月末給料分";
    private static string Money(long? n)=>n is long v?$"{v:N0} 円":"未確定";
    private static string Difference(long? n)=>n is long v?(v==0?"0 円（一致）":$"{v:+#,0;-#,0;0} 円（不一致）"):"判定保留";
    private string M(string field,DateOnly? d=null)=>store.Get(Key(d??month),field);
    private string S(string field)=>store.Setting(field);
    public MainWindow(string[] args)
    {
        string? Arg(string name){int i=Array.IndexOf(args,name);return i>=0&&i+1<args.Length?args[i+1]:null;}
        var defaultDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WelfareAudit","WpfPreview");
        store=new Store(Arg("--data-dir")??defaultDir);
        month=DateOnly.FromDateTime(DateTime.Today);
        if(DateOnly.TryParseExact(Arg("--month")+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d))month=d;
        month=new(month.Year,month.Month,1);
        Title="生活保護費検算 — WPF試作版";
        Width=Math.Min(1240,SystemParameters.WorkArea.Width);Height=Math.Min(850,SystemParameters.WorkArea.Height);MinWidth=860;MinHeight=560;
        WindowStartupLocation=WindowStartupLocation.CenterScreen; Background=B("#FAFAFA");
        FontFamily=new FontFamily("Yu Gothic UI"); FontSize=14;
        var root=new DockPanel();
        var header=new StackPanel{Background=white};
        var navbar=new WrapPanel{Margin=new Thickness(18,8,18,8)};
        var brand=T("生活保護費検算",20,true);brand.Margin=new(0,5,16,0);navbar.Children.Add(brand);
        string[] names={"当月にやること","月別支給明細・検算","計算・変更履歴","設定"};
        for(int i=0;i<names.Length;i++){int ix=i;var b=Btn(names[i],"nav"+i,()=>{tab=ix;Render();});nav.Add(b);navbar.Children.Add(b);}
        header.Children.Add(navbar);
        header.Children.Add(new Border{Height=1,Background=line});
        var bar=new DockPanel{Margin=new Thickness(20,8,20,5)};
        var months=new StackPanel{Orientation=Orientation.Horizontal};
        months.Children.Add(Btn("前年","yearPrev",()=>Move(-12)));
        months.Children.Add(Btn("前月","monthPrev",()=>Move(-1)));
        months.Children.Add(Btn("翌月","monthNext",()=>Move(1)));
        months.Children.Add(Btn("翌年","yearNext",()=>Move(12)));
        DockPanel.SetDock(months,Dock.Right);bar.Children.Add(months);
        title.FontSize=23;title.FontWeight=FontWeights.Bold;bar.Children.Add(title);header.Children.Add(bar);
        status.Margin=new(20,0,20,7);status.Foreground=muted;status.Text="試作版・制度基準表の移植前／旧版の保存先は変更しません";header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Background=white,LastChildFill=true,Margin=new Thickness(0),Height=46};
        var save=Btn("今すぐ保存","save",()=>Save());save.Background=ink;save.Foreground=white;save.Margin=new(8,5,20,5);
        DockPanel.SetDock(save,Dock.Right);footer.Children.Add(save);
        var info=T("試作版  ·  入力はこの版専用の保存先に自動保存",12,false,muted);info.Margin=new(20,13,0,0);footer.Children.Add(info);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;scroll.Content=page;AutomationProperties.SetAutomationId(scroll,"pageScroll");
        page.Margin=new(20,10,20,20);root.Children.Add(scroll);Content=root;
        timer.Tick+=(_,_)=>{timer.Stop();Save();};
        Closing+=(_,e)=>{timer.Stop();if(!Save())e.Cancel=true;};
        Render();
    }
    private TextBlock T(string text,int size=14,bool bold=false,Brush? brush=null)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=brush??ink,VerticalAlignment=VerticalAlignment.Center};
    private Button Btn(string text,string id,Action action){var b=new Button{Margin=new(0,0,6,0)};var label=new TextBlock{Text=text};label.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding("Foreground"){Source=b});b.Content=label;AutomationProperties.SetName(b,text);AutomationProperties.SetAutomationId(b,id);b.Click+=(_,_)=>action();return b;}
    private StackPanel Card(string heading,bool compact=false)
    {
        var s=new StackPanel();
        if(heading!=""){s.Children.Add(T(heading,18,true));s.Children.Add(new Border{Height=1,Background=line,Margin=compact?new(0,5,0,5):new(0,10,0,12)});}
        page.Children.Add(new Border{Background=white,BorderBrush=line,BorderThickness=new(1),CornerRadius=new(10),Padding=new(compact?10:16),Margin=new(0,0,0,compact?8:14),Child=s});
        return s;
    }
    private Grid GridCols(params double[] widths){var g=new Grid();foreach(var v in widths)g.ColumnDefinitions.Add(new(){Width=new GridLength(v,GridUnitType.Star)});return g;}
    private static void Put(Grid g,UIElement e,int col){Grid.SetColumn(e,col);g.Children.Add(e);}
    private void Out(Panel p,string id,int size=16,bool bold=true,TextAlignment align=TextAlignment.Right)
    {var t=T("未確定",size,bold);t.TextAlignment=align;t.Margin=new(0,5,0,5);AutomationProperties.SetAutomationId(t,id);outputs[id]=t;p.Children.Add(t);}
    private void Show(string id,string value){if(outputs.TryGetValue(id,out var t)){t.Text=value;if(id is "postDiff" or "totalDiff")t.Foreground=value.Contains("（一致）")?B("#166534"):value.Contains("（不一致）")?B("#B91C1C"):muted;}}
    private TextBox Input(string id,string initial,Action<string> write,bool number=true)
    {
        var box=new TextBox{Text=initial,TextAlignment=number?TextAlignment.Right:TextAlignment.Left,Margin=new(0,4,0,4)};
        AutomationProperties.SetAutomationId(box,id);
        box.TextChanged+=(_,_)=>{if(building)return;write(box.Text);Changed();};return box;
    }
    private void Changed(){dirty=true;status.Text="変更あり · 自動保存します";Refresh();timer.Stop();timer.Start();}
    private void Move(int delta){if(!Save())return;month=month.AddMonths(delta);Render();}
    private void Render()
    {
        building=true;try{
            page.Children.Clear();outputs.Clear();
            title.Text=YM(month)+"　"+new[]{"当月にやること","月別支給明細・検算","計算・変更履歴","設定"}[tab];
            for(int i=0;i<nav.Count;i++){nav[i].Background=i==tab?ink:white;nav[i].Foreground=i==tab?white:ink;nav[i].BorderBrush=i==tab?ink:line;}
            if(tab==0)Tasks();else if(tab==1)AuditPage();else if(tab==2)History();else Settings();
        }finally{building=false;}scroll.ScrollToTop();Refresh();
    }
    private void Field(Panel p,string label,string id,string initial,Action<string> setter,bool num=true)
    {p.Children.Add(T(label,13,false,muted));p.Children.Add(Input(id,initial,setter,num));}
    private void MonthField(Panel p,string label,string field,bool num=true,DateOnly? d=null)
    {var date=d??month;Field(p,label,field,M(field,date),v=>store.Set(Key(date),field,v),num);}
    private void SettingField(Panel p,string label,string field,bool num=true)
    {Field(p,label,field,S(field),v=>store.State.Settings[field]=v,num);}
    private void CompareRow(Panel parent,string label,string left,string right,string? leftResult=null,string? rightResult=null,string? note=null,bool compact=false)
    {
        var row=GridCols(1.05,1.25,1.25);row.Margin=new(0,1,0,1);Put(row,T(label,14),0);
        var a=new StackPanel{Margin=new(10,0,6,0)};var b=new StackPanel{Margin=new(10,0,0,0)};
        void Add(StackPanel panel,string field,string? result)
        {
            if(result!=null){Out(panel,result);if(compact)((TextBlock)panel.Children[panel.Children.Count-1]).Margin=new(0,3,0,3);}
            else
            {
                var input=Input(field,M(field),v=>store.Set(Key(month),field,v));
                if(compact){input.MinHeight=30;input.Height=31;input.Padding=new(8,2,8,2);input.Margin=new(0,1,0,1);}
                panel.Children.Add(input);
            }
        }
        Add(a,left,leftResult);Add(b,right,rightResult);
        if(note!=null&&!compact)b.Children.Add(T(note,11,false,muted));
        if(note!=null&&compact)AutomationProperties.SetHelpText(b,note);
        Put(row,a,1);Put(row,b,2);parent.Children.Add(row);
        parent.Children.Add(new Border{Height=1,Background=line,Margin=new(0,compact?0:2,0,compact?0:1)});
    }
    private void Columns(Panel p)
    {var g=GridCols(1.05,1.25,1.25);Put(g,T("項目",13,true,muted),0);Put(g,T("役所側（明細の記載額）",15,true),1);Put(g,T("自分側（入力・自動計算）",15,true),2);p.Children.Add(g);}
    private void AuditPage()
    {
        var top=Card("",true);var grid=GridCols(1,1,1,1);
        for(int i=0;i<4;i++)
        {
            var p=new StackPanel{Margin=new(8,0,8,0)};
            string[] captions={"役所側・精算後支給額","役所側・総支給額（通知）","自分側・精算後支給額","自分側・総支給額（自動）"};
            p.Children.Add(T(captions[i],12,true,muted));
            if(i==1){var input=Input("notice",M("notice"),v=>store.Set(Key(month),"notice",v));input.FontSize=22;input.FontWeight=FontWeights.SemiBold;input.Height=34;input.MinHeight=34;input.Padding=new(8,1,8,1);p.Children.Add(input);}
            else Out(p,new[]{"oPost","","sPost","sTotal"}[i],26,true,TextAlignment.Left);
            Put(grid,new Border{BorderBrush=line,BorderThickness=new(i==0?0:1,0,0,0),Child=p},i);
        }
        top.Children.Add(grid);
        var aid=GridCols(1,1);
        foreach(var (index,prefix,caption) in new[]{(0,"o","役所側 一時支給内訳"),(1,"s","自分側 一時支給内訳")})
        {
            var p=new StackPanel{Margin=new(8,3,8,0)};
            Out(p,prefix+"Aid",12,false,TextAlignment.Left);AutomationProperties.SetHelpText(p,caption);Put(aid,p,index);
        }
        top.Children.Add(aid);
        var diff=GridCols(1,1);
        foreach(var (index,caption,id) in new[]{(0,"精算後支給額の差額","postDiff"),(1,"総支給額の差額","totalDiff")})
        {
            var p=new DockPanel{Margin=new(8,1,8,0)};var label=T(caption,12,false,muted);DockPanel.SetDock(label,Dock.Left);p.Children.Add(label);Out(p,id,16,true,TextAlignment.Right);
            Put(diff,new Border{CornerRadius=new(6),Background=B("#F4F4F5"),Padding=new(8,0,8,0),Child=p},index);
        }
        top.Children.Add(diff);
        var baseCard=Card("支給額の内訳",true);Columns(baseCard);
        CompareRow(baseCard,"① 最低生活費","oMin","",rightResult:"sMin",compact:true);
        CompareRow(baseCard,"② 前月精算額","oAdj","",rightResult:"sAdj",note:"下の精算区画で変更可",compact:true);
        CompareRow(baseCard,"③ 見込み収入認定額","","",leftResult:"oEstimate",rightResult:"sEstimate",compact:true);
        CompareRow(baseCard,"④ その他収入","oOther","sOther",compact:true);
        CompareRow(baseCard,"⑤ 当月支給額（精算前）","","",leftResult:"oBefore",rightResult:"sBefore",compact:true);
        CompareRow(baseCard,"⑥ 精算後支給額（記載／計算）","oPostRecorded","",rightResult:"sAfter",compact:true);
        CompareRow(baseCard,"⑦ 期末一時扶助","oTerm","sTerm",compact:true);
        CompareRow(baseCard,"調整一時支払","oExtra","sExtra",compact:true);
        CompareRow(baseCard,"⑧ 総支給額（再計算）","","",leftResult:"oComputed",rightResult:"sComputed",compact:true);
        Out(baseCard,"oNoticeCheck",13,false,TextAlignment.Left);
        var jump=new WrapPanel();jump.Children.Add(Btn("当月見込みへ","jumpForecast",()=>forecastSection?.BringIntoView()));jump.Children.Add(Btn("前月精算へ","jumpActual",()=>actualSection?.BringIntoView()));page.Children.Add(jump);
        var months=Audit.ReportMonths(month);
        var f=Card("当月の見込み収入認定額");forecastSection=f;
        f.Children.Add(T($"{YM(months.ForecastWork)}勤務分（{Pay(months.ForecastPay)}）／{YM(months.Report)}報告 → {YM(month)}支給",13,false,muted));Columns(f);
        CompareRow(f,"常用収入見込額","ofGross","sfGross",note:"空欄なら報告から自動参照");
        CompareRow(f,"交通費控除","ofTransit","sfTransit",note:"空欄なら報告から自動参照");
        CompareRow(f,"基礎控除（右は手動変更）","ofBasic","sfBasic");
        CompareRow(f,"基礎控除（自動結果）","","",leftResult:"ofBasicShown",rightResult:"sfBasicShown");
        CompareRow(f,"収入認定額（記載／手動変更）","ofRecognized","sfRecognized");
        CompareRow(f,"収入認定額（再計算）","","",leftResult:"ofRec",rightResult:"sfRec");
        Out(f,"forecastRef",13,false,TextAlignment.Left);
        var a=Card("前月分の実績収入認定額・精算");actualSection=a;
        a.Children.Add(T($"{YM(months.ActualWork)}勤務分（{Pay(months.ActualPay)}）／{YM(months.Report)}明細報告 → {YM(month)}精算",13,false,muted));Columns(a);
        CompareRow(a,"常用収入（実績）","oaGross","saGross",note:"空欄なら報告から自動参照");
        CompareRow(a,"交通費控除","oaTransit","saTransit",note:"空欄なら報告から自動参照");
        CompareRow(a,"雇用保険料等","oaInsurance","saInsurance");
        CompareRow(a,"その他必要経費","oaExpense","saExpense");
        CompareRow(a,"基礎控除（右は手動変更）","oaBasic","saBasic");
        CompareRow(a,"基礎控除（自動結果）","","",leftResult:"oaBasicShown",rightResult:"saBasicShown");
        CompareRow(a,"実績収入認定額（記載／手動変更）","oaRecognized","saRecognized");
        CompareRow(a,"実績収入認定額（再計算）","","",leftResult:"oaRec",rightResult:"saRec");
        CompareRow(a,"前月の最低生活費","oPrevMin","sPrevMin",note:"右空欄なら前月設定");
        CompareRow(a,"前月のその他収入","oPrevOther","sPrevOther");
        CompareRow(a,"前月の見込み収入認定額","oPrevEstimate","sPrevEstimate",note:"右空欄なら前月検算から参照");
        CompareRow(a,"⑦ 変更後支給額","","",leftResult:"oNew",rightResult:"sNew");
        CompareRow(a,"⑧ 変更前支給額（左記載）","oPrevBefore","",rightResult:"sOld");
        CompareRow(a,"⑨ 精算額（再計算）","","",leftResult:"oSettlement",rightResult:"sSettlement");
        CompareRow(a,"自己精算の手動変更（任意）","oAdjDetail","sAdjOverride",note:"役所左は記載精算額の予備欄");
        Out(a,"settlementNote",13,false,TextAlignment.Left);
        var c=Card("最低生活費の計算根拠（試作）");
        c.Children.Add(T("制度基準表は未移植。設定の入力値を使用し、年度別の法令適合は未確認です。",13,false,muted));
        Out(c,"minFormula",15,false,TextAlignment.Left);
        MonthField(c,"対象月の自分側最低生活費（任意の上書き）","sMinOverride");
        var dates=Card("支給・参照記録");MonthField(dates,"支給・通知日","noticeDate",false);MonthField(dates,"備考","auditMemo",false);
    }
    private StackPanel? forecastSection,actualSection;
    private long? N(string v,bool signed=false)=>Audit.ParseYen(v,signed);
    private long? V(string field,DateOnly? d=null,bool signed=false)=>N(M(field,d),signed);
    private long? Fallback(string field,string reportField,DateOnly d)=>V(field,d)??V(reportField,d.AddMonths(-1));
    private long? Minimum(DateOnly d)
    {
        if(V("sMinOverride",d) is long manual)return manual;
        var a=N(S("first"));var b=N(S("second"));var r=N(S("rent"));
        if(a is null||b is null||r is null)return null;
        return a+b+r+(N(S("special"))??0)+(V("winter",d)??0);
    }
    private Audit.Recognition Recognition(string prefix,bool actual,DateOnly d,bool official,bool useOverride)
    {
        long? gross=official?V(prefix+"Gross",d):Fallback(prefix+"Gross",actual?"aGross":"fGross",d);
        long? transit=official?V(prefix+"Transit",d):Fallback(prefix+"Transit",actual?"aTransit":"fTransit",d);
        long? basic=V(prefix+"Basic",d);long? recog=useOverride?V(prefix+"Recognized",d):null;
        if(official&&basic is null)return new(null,recog);
        return Audit.Recognize(new(gross,transit,basic,
            actual?(official?V(prefix+"Insurance",d):Fallback(prefix+"Insurance","aInsurance",d)):null,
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
        var self=Audit.Calculate(Minimum(month),sf.Amount,sAdj,V("sOther"),V("sTerm"),V("sExtra"));
        var official=Audit.Calculate(V("oMin"),of.Amount,oAdj,V("oOther"),V("oTerm"),V("oExtra"));
        long? post=V("oPostRecorded")??official?.AfterSettlement;
        var notice=V("notice");bool provisional=sAdj is null;
        Show("oPost",Money(post));Show("sPost",Money(self?.AfterSettlement)+(self!=null&&provisional?"（暫定）":""));
        Show("oAid",$"期末 {Money(V("oTerm")??0)} ＋ 調整 {Money(V("oExtra")??0)}");Show("sAid",$"期末 {Money(V("sTerm")??0)} ＋ 調整 {Money(V("sExtra")??0)}");
        Show("sTotal",Money(self?.Total)+(self!=null&&provisional?"（暫定）":""));
        Show("postDiff",provisional?"精算未確定":Difference(Audit.Difference(self?.AfterSettlement,post)));
        Show("totalDiff",provisional?"精算未確定":Difference(Audit.Difference(self?.Total,notice)));
        Show("sMin",Money(Minimum(month)));Show("sAdj",sAdj is null?"未確定（暫定0円）":Money(sAdj));
        Show("oEstimate",Money(of.Amount));Show("sEstimate",Money(sf.Amount));Show("oBefore",Money(official?.BeforeSettlement));Show("sBefore",Money(self?.BeforeSettlement));
        Show("sAfter",Money(self?.AfterSettlement));Show("oComputed",Money(official?.Total));Show("sComputed",Money(self?.Total));
        Show("oNoticeCheck","役所記載値からの再計算 − 通知額："+Difference(Audit.Difference(official?.Total,notice)));
        Show("forecastRef",$"報告から参照：見込み {M("fGross",prev)} 円 ／ 交通費 {M("fTransit",prev)} 円（上書き入力優先）");
        Show("oNew",Money(officeNew));Show("sNew",Money(selfSet?.After));Show("sOld",Money(selfSet?.Before));Show("oSettlement",Money(officeSettlement));Show("sSettlement",Money(selfSet?.Adjustment));
        Show("settlementNote",$"変更後 − 変更前：役所 {Money(officeNew)} − {Money(officeOld)} ／ 自分 {Money(selfSet?.After)} − {Money(selfSet?.Before)}");
        Show("minFormula",$"第1類 {S("first")} ＋ 第2類 {S("second")} ＋ 住宅 {S("rent")} ＋ 特例等 {S("special")} ＋ 冬季 {M("winter")} ＝ {Money(Minimum(month))}");
        return $"最低生活費 {Money(Minimum(month))}; 見込み {Money(sf.Amount)}; 精算 {Money(sAdj)}; 精算前 {Money(self?.BeforeSettlement)}; 精算後 {Money(self?.AfterSettlement)}; 総額 {Money(self?.Total)}; 役所通知 {Money(notice)}";
    }
    private void Refresh()
    {
        if(tab!=1)return;
        try{Calculate();if(lastError!="")status.Text="入力エラーを解消しました";lastError="";}
        catch(FormatException){lastError="数値の形式を確認してください";status.Text=lastError;foreach(var t in outputs.Values)t.Text="確認中";}
        catch(OverflowException){lastError="数値が大きすぎます";status.Text=lastError;foreach(var t in outputs.Values)t.Text="確認中";}
    }
    private void Tasks()
    {
        var choices=new WrapPanel{Margin=new(0,0,0,14)};string[] texts={"当月チェックリスト","見込み報告一覧","給与明細報告一覧"};
        for(int i=0;i<texts.Length;i++){int ix=i;var b=Btn(texts[i],"reportTab"+i,()=>{sub=ix;Render();});if(i==sub){b.Background=ink;b.Foreground=white;}choices.Children.Add(b);}page.Children.Add(choices);
        if(sub!=0)
        {
            var h=new DockPanel{Margin=new(0,0,0,12)};
            var heading=new StackPanel();
            heading.Children.Add(T(sub==1?"見込み報告一覧":"給与明細報告一覧",25,true));
            heading.Children.Add(T($"{month.Year}年の報告履歴と翌月の予定",13,false,muted));
            h.Children.Add(heading);page.Children.Add(h);
            var workerLine=T("担当ケースワーカー： "+(S("worker")==""?"未設定":S("worker")),14,true);
            workerLine.Margin=new(0,0,0,10);page.Children.Add(workerLine);
            ReportList(sub==1);return;
        }
        var worker=Card("担当ケースワーカー");SettingField(worker,"現在の担当者（変更まで保存）","worker",false);
        foreach(bool forecast in new[]{false,true})
        {
            string p=forecast?"f":"a";var work=month.AddMonths(forecast?-1:-2);var pay=month.AddMonths(forecast?0:-1);
            var c=Card(forecast?"給与見込み報告":"給与明細提出");
            c.Children.Add(T($"{YM(work)}勤務分（{Pay(pay)}） → {YM(month.AddMonths(1))}支給",16,true));
            var ck=new CheckBox{Content="報告完了",IsChecked=M(p+"Done")=="1",Margin=new(0,10,0,8)};
            AutomationProperties.SetAutomationId(ck,p+"Done");ck.Checked+=(_,_)=>{store.Set(Key(month),p+"Done","1");if(M(p+"Worker")=="")store.Set(Key(month),p+"Worker",S("worker"));Changed();};ck.Unchecked+=(_,_)=>{store.Set(Key(month),p+"Done","0");Changed();};c.Children.Add(ck);
            var g=GridCols(1,1);var l=new StackPanel{Margin=new(0,0,12,0)};var r=new StackPanel{Margin=new(12,0,0,0)};
            MonthField(l,"報告予定日",p+"Plan",false);MonthField(r,"実際の報告日",p+"Date",false);
            MonthField(l,forecast?"見込み給与額":"実際給与総額",p+"Gross");MonthField(r,"交通費",p+"Transit");
            MonthField(l,"通勤回数",p+"Trips");if(!forecast)MonthField(r,"雇用保険料等",p+"Insurance");
            MonthField(r,"報告時の担当者（任意）",p+"Worker",false);
            Put(g,l,0);Put(g,r,1);c.Children.Add(g);MonthField(c,"備考",p+"Memo",false);
        }
        var next=Card("来月にやること");var nm=month.AddMonths(1);
        next.Children.Add(T($"給与明細提出：{YM(nm.AddMonths(-2))}勤務分（{Pay(nm.AddMonths(-1))}）　予定 {M("aPlan",nm)}"));
        next.Children.Add(T($"給与見込み報告：{YM(nm.AddMonths(-1))}勤務分（{Pay(nm)}）　予定 {M("fPlan",nm)}"));
        next.Children.Add(Btn("来月の予定を入力","nextPlan",()=>Move(1)));
    }
    private void ReportList(bool forecast)
    {
        string p=forecast?"f":"a";var dates=new List<DateOnly>();
        for(int i=1;i<=12;i++){var d=new DateOnly(month.Year,i,1);if(new[]{"Date","Plan","Gross","Done","Memo"}.Any(f=>M(p+f,d)!=""))dates.Add(d);}
        var next=month.AddMonths(1);if(!dates.Contains(month))dates.Add(month);if(!dates.Contains(next))dates.Add(next);
        foreach(bool done in new[]{false,true})
        {
            var items=dates.Where(d=>(M(p+"Done",d)=="1")==done).OrderByDescending(d=>done?d:DateOnly.MaxValue.AddDays(-d.DayNumber)).ToList();
            var card=Card("");
            var caption=T((done?"✓ 報告済み":"○ 今後の報告予定")+$"（{items.Count}件）",18,true,done?B("#166534"):B("#92400E"));
            card.Children.Add(new Border{Background=done?B("#F0F7EE"):B("#FFF7ED"),CornerRadius=new(6),Padding=new(10,6,10,6),Child=caption});
            var header=GridCols(1.05,1.55,1.15,1.2,.8);int col=0;
            foreach(var s in new[]{"報告日・状況","勤務月・給与支払月",forecast?"見込み額":"給与額","支給反映月","操作"})
                Put(header,T(s,12,false,muted),col++);
            header.Margin=new(0,9,0,5);card.Children.Add(header);card.Children.Add(new Border{Height=1,Background=line});
            foreach(var d in items)
            {
                var row=GridCols(1.05,1.55,1.15,1.2,.8);row.Margin=new(0,8,0,8);
                var a=new StackPanel();a.Children.Add(T(M(p+(done?"Date":"Plan"),d) is string date&&date!=""?date:"日付未定",14,true));
                a.Children.Add(T(done?"✓ 報告済み":"○ 報告予定",12,true,done?B("#167044"):B("#94621C")));
                var b=new StackPanel();b.Children.Add(T(YM(d.AddMonths(forecast?-1:-2))+"勤務分",16,true));b.Children.Add(T(Pay(d.AddMonths(forecast?0:-1)),14,false,muted));
                var c=new StackPanel();c.Children.Add(T(forecast?"見込み額":"給与額",12,false,muted));
                string amount;try{amount=Money(N(M(p+"Gross",d)));}catch(FormatException){amount="入力確認";}
                c.Children.Add(T(amount,22,true));
                var trips=M(p+"Trips",d);var transit=M(p+"Transit",d);
                c.Children.Add(T("通勤 "+(trips==""?"未定":trips+"回")+(transit==""?"":" ／ "+transit+"円"),12,false,muted));
                var e=new StackPanel();e.Children.Add(T(YM(d.AddMonths(1))+"支給分",14,true,B("#1D4E89")));
                var workerName=M(p+"Worker",d);if(workerName!="")e.Children.Add(T(workerName,12,false,muted));
                var ops=new StackPanel{Margin=new(5,0,0,0)};ops.Children.Add(Btn("編集","edit"+p+Key(d),()=>{if(Save()){month=d;sub=0;Render();}}));
                Put(row,a,0);Put(row,b,1);Put(row,c,2);Put(row,e,3);Put(row,ops,4);card.Children.Add(row);card.Children.Add(new Border{Height=1,Background=line});
            }
            if(items.Count==0)card.Children.Add(T("記録はありません",14,false,muted));
        }
    }
    private void History()
    {
        var c=Card("計算・変更履歴");
        foreach(var entry in store.State.History.Where(x=>x.Month==Key(month)).Reverse().Take(100))
        {c.Children.Add(T(entry.Timestamp,12,false,muted));c.Children.Add(T(entry.Description));c.Children.Add(new Border{Height=1,Background=line,Margin=new(0,8,0,8)});}
        if(!store.State.History.Any(x=>x.Month==Key(month)))c.Children.Add(T("この月の履歴はありません"));
    }
    private void Settings()
    {
        var c=Card("基本設定");SettingField(c,"市区町村","city",false);SettingField(c,"世帯人数","count");SettingField(c,"年齢","age");SettingField(c,"住宅扶助","rent");
        var b=Card("基準額（試作・手入力）");b.Children.Add(T("自動基準表は未移植です。入力値から合算します。",13,false,muted));
        SettingField(b,"第1類","first");SettingField(b,"第2類","second");SettingField(b,"特例等の固定加算","special");MonthField(b,"対象月の冬季加算","winter");
        var f=Card("保存先（試作専用）");f.Children.Add(T(store.Folder,13,false,muted));f.Children.Add(T("旧版とは別のJSONに保存。旧版データの自動移行は未対応。",13,false,muted));
    }
    private bool Save()
    {
        if(!dirty)return true;
        try
        {
            string description;try{description=Calculate();}catch(FormatException){description="入力値の確認が必要（未確定）";}catch(OverflowException){description="金額範囲の確認が必要（未確定）";}
            var entry=new HistoryItem(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),Key(month),description);
            store.State.History.Add(entry);
            try{store.Save();}catch{store.State.History.RemoveAt(store.State.History.Count-1);throw;}
            dirty=false;status.Text=lastError==""?"保存済み":"保存済み · "+lastError;return true;
        }
        catch(Exception ex){status.Text="保存失敗： "+ex.Message;return false;}
    }
}
