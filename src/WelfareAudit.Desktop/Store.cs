using System.IO;
using System.Text.Json;
namespace WelfareAudit.Desktop;

public sealed class LocalState
{
    public int Schema { get; set; } = 1;
    public Dictionary<string,string> Settings { get; set; } = new();
    public Dictionary<string,Dictionary<string,string>> Months { get; set; } = new();
    public List<HistoryItem> History { get; set; } = new();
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
        if(State.Schema!=1 || State.Settings is null || State.Months is null || State.History is null) throw new InvalidDataException("未対応の保存形式です。元のファイルは変更していません。");
    }
    public string Get(string month,string field) => State.Months.TryGetValue(month,out var data)&&data.TryGetValue(field,out var s)?s:"";
    public void Set(string month,string field,string value)
    {
        if(!State.Months.TryGetValue(month,out var data)) State.Months[month]=data=new();
        data[field]=value;
    }
    public string Setting(string field)=>State.Settings.GetValueOrDefault(field,"");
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
