using System.IO;
using System.Text.Json;
namespace WelfareAudit.Desktop;

public sealed class LocalState
{
    public int Schema { get; set; } = 1;
    public Dictionary<string,string> Settings { get; set; } = new();
    public Dictionary<string,Dictionary<string,string>> Months { get; set; } = new();
    public List<HistoryItem> History { get; set; } = new();
    public Dictionary<string,Dictionary<string,string>> RateSnapshots { get; set; } = new();
    public string RateDefaultsMonth { get; set; } = "";
}
public sealed record HistoryItem(string Timestamp,string Month,string Description);
public sealed class Store
{
    public string Folder { get; }
    public string PathName => Path.Combine(Folder,"preview-state.json");
    public LocalState State { get; }
    private readonly JsonSerializerOptions options = new(){WriteIndented=true};
    public Store(string folder)
    {
        Folder=Path.GetFullPath(folder);
        State=File.Exists(PathName)
            ? JsonSerializer.Deserialize<LocalState>(File.ReadAllText(PathName),options) ?? throw new InvalidDataException("保存データを読み込めません")
            : new LocalState();
        if(State.Schema!=1 || State.Settings is null || State.Months is null || State.History is null || State.RateSnapshots is null || State.RateDefaultsMonth is null) throw new InvalidDataException("未対応の保存形式です。元のファイルは変更していません。");
    }
    public string Get(string month,string field) => State.Months.TryGetValue(month,out var data)&&data.TryGetValue(field,out var s)?s:"";
    public void Set(string month,string field,string value)
    {
        if(!State.Months.TryGetValue(month,out var data)) State.Months[month]=data=new();
        data[field]=value;
    }
    public string Setting(string field)=>State.Settings.GetValueOrDefault(field,"");
    // Preserve the exact rate inputs, including missing values, independently of later defaults.
    // Existing JSON without this optional property remains readable.
    private static readonly string[] RateKeys={"city","count","age","rent","first","second","special","verifiedProfile"};
    private static bool IsRateKey(string field)=>Array.IndexOf(RateKeys,field)>=0;
    private static readonly string[] AuditKeys={"oMin","oAdj","oOther","oPostRecorded","notice","ofGross","sfGross","ofRecognized","sfRecognized","oaGross","saGross","oTerm","sTerm","sAdjOverride","sMinOverride","oPrevMin","sPrevMin"};
    private Dictionary<string,string> CopyDefaults()=>RateKeys.ToDictionary(k=>k,k=>Setting(k));
    public string SettingForMonth(string month,string field)
        =>IsRateKey(field)&&State.RateSnapshots.TryGetValue(month,out var snapshot)?snapshot.GetValueOrDefault(field,""):Setting(field);
    public void PreserveRateInputs(string month)
    {
        if(!State.RateSnapshots.ContainsKey(month))State.RateSnapshots[month]=CopyDefaults();
    }
    public void PreserveRecordedRates()
    {
        foreach(var pair in State.Months)
        {
            bool Has(string k)=>pair.Value.TryGetValue(k,out var v)&&!string.IsNullOrWhiteSpace(v);
            if(!AuditKeys.Any(Has))continue;
            PreserveRateInputs(pair.Key);
            // The previous month's minimum is a separate calculation condition.
            // Freeze its defaults when actual-income reconciliation depends on them.
            if(!Has("sPrevMin")&&(Has("saGross")||Has("saRecognized"))&&
                DateOnly.TryParseExact(pair.Key+"-01","yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var d)&&
                d>new DateOnly(1,1,1))
                PreserveRateInputs(d.AddMonths(-1).ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture));
        }
    }
    public void SetRateInput(string month,string field,string value)
    {
        if(!IsRateKey(field)){State.Settings[field]=value;return;}
        PreserveRecordedRates();
        PreserveRateInputs(month);
        State.RateSnapshots[month][field]=value;
        // Editing an earlier month must not replace the defaults for newly created months.
        if(string.CompareOrdinal(month,State.RateDefaultsMonth)>=0)
        {
            if(month!=State.RateDefaultsMonth)
            {
                foreach(var key in RateKeys)State.Settings[key]=State.RateSnapshots[month].GetValueOrDefault(key,"");
                State.RateDefaultsMonth=month;
            }
            State.Settings[field]=value;
        }
    }
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        string temp=PathName+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(stream,State,options);
            stream.Flush(true);
        }
        if(File.Exists(PathName)) File.Replace(temp,PathName,PathName+".bak");
        else File.Move(temp,PathName);
    }
}
