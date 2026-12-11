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
    public static string ResolveFolder(string defaultFolder,string? preferenceFile)
    {
        if(preferenceFile is null||!File.Exists(preferenceFile))return defaultFolder;
        var selected=File.ReadAllText(preferenceFile).Trim();
        if(!Path.IsPathFullyQualified(selected)||!File.Exists(Path.Combine(selected,"preview-state.json")))
            throw new InvalidDataException("設定された保存先にアクセスできません。元のデータを保護するため起動を中止します。保存先を確認してください。");
        return selected;
    }
    public static void RememberFolder(string preferenceFile,string folder)
    {
        folder=Path.GetFullPath(folder);
        if(!File.Exists(Path.Combine(folder,"preview-state.json")))throw new IOException("保存データがありません。");
        _=new Store(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(preferenceFile))!);
        string temp=preferenceFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using(var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(false),1024,true)){writer.Write(folder);writer.Flush();}
                stream.Flush(true);
            }
            if(File.Exists(preferenceFile))File.Replace(temp,preferenceFile,preferenceFile+".bak");
            else File.Move(temp,preferenceFile);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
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
    // Recovery is deliberately separate from the live data directory. The backup
    // and the present state remain unchanged, even if validation fails.
    public static void RestoreBackupCandidate(string source,string destination)
    {
        source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        static bool Below(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||
            a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        if(Below(destination,source)||Below(source,destination)||Directory.Exists(destination)||File.Exists(destination))
            throw new IOException("復元先には別の新規フォルダーを指定してください。");
        static void CheckLink(string p)
        {
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクされた保存先は復元できません。");
        }
        CheckLink(source);
        string backup=Path.Combine(source,"preview-state.json.bak");
        CheckLink(backup);
        var parent=Path.GetDirectoryName(destination)??throw new IOException("復元先が無効です。");
        Directory.CreateDirectory(parent);
        var temp=Path.Combine(parent,".welfare-restore-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            void Copy(string from,string to)
            {
                CheckLink(from);Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from,to,false);
            }
            void CopyTree(string from,string to)
            {
                CheckLink(from);Directory.CreateDirectory(to);
                foreach(var file in Directory.EnumerateFiles(from))Copy(file,Path.Combine(to,Path.GetFileName(file)));
                foreach(var dir in Directory.EnumerateDirectories(from))CopyTree(dir,Path.Combine(to,Path.GetFileName(dir)));
            }
            Copy(backup,Path.Combine(temp,"preview-state.json"));
            var candidate=new Store(temp);
            if(candidate.State.Months.Values.Any(v=>v is null||v.Values.Any(x=>x is null))||
               candidate.State.RateSnapshots.Values.Any(v=>v is null||v.Values.Any(x=>x is null))||
               candidate.State.Settings.Values.Any(x=>x is null)||
               candidate.State.History.Any(x=>x is null||x.Month is null||x.Timestamp is null||x.Description is null))
                throw new InvalidDataException("復元データに不正な項目があります。");
            // Preserve any migrated source evidence and the recovery inputs, byte-for-byte.
            var legacy=Path.Combine(source,"LegacyOriginals");
            if(Directory.Exists(legacy))CopyTree(legacy,Path.Combine(temp,"LegacyOriginals"));
            var report=Path.Combine(source,"migration-report.json");
            if(File.Exists(report))Copy(report,Path.Combine(temp,"migration-report.json"));
            var recovery=Path.Combine(temp,"RecoveryOriginals");
            Copy(Path.Combine(temp,"preview-state.json"),Path.Combine(recovery,"restored-backup.json"));
            var current=Path.Combine(source,"preview-state.json");
            if(File.Exists(current))Copy(current,Path.Combine(recovery,"previous-current.json"));
            File.WriteAllText(Path.Combine(temp,"recovery-note.txt"),
                "直前の保存バックアップから作成した別フォルダーです。元の保存先は変更していません。復元時点より後の変更は反映されません。旧版原本と復元前のデータを保全しています。");
            Directory.Move(temp,destination);
        }
        catch
        {
            if(Directory.Exists(temp))Directory.Delete(temp,true);
            throw;
        }
    }
    // Copy only the application's own files into a new folder. Never merge or
    // overwrite a folder selected by the user, and never remove the original.
    public void CopyToNewFolder(string destination)
    {
        var source=Path.TrimEndingDirectorySeparator(Folder);
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        static bool Below(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||
            a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        if(Below(destination,source)||Below(source,destination)||Directory.Exists(destination)||File.Exists(destination))
            throw new IOException("別の新規フォルダーを指定してください。");
        static void CheckLink(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクされたフォルダーはコピーできません。");
        }
        string parent=Path.GetDirectoryName(destination)??throw new IOException("保存先が無効です。");
        Directory.CreateDirectory(parent);
        var temp=Path.Combine(parent,".welfare-copy-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // For a brand-new unsaved store, write the current state only to the candidate.
            if(Directory.Exists(source))CheckLink(source);
            void Copy(string from,string to)
            {
                CheckLink(from);Directory.CreateDirectory(Path.GetDirectoryName(to)!);File.Copy(from,to,false);
            }
            void Tree(string from,string to)
            {
                CheckLink(from);Directory.CreateDirectory(to);
                foreach(var f in Directory.EnumerateFiles(from))Copy(f,Path.Combine(to,Path.GetFileName(f)));
                foreach(var d in Directory.EnumerateDirectories(from))Tree(d,Path.Combine(to,Path.GetFileName(d)));
            }
            if(File.Exists(PathName))Copy(PathName,Path.Combine(temp,"preview-state.json"));
            else File.WriteAllText(Path.Combine(temp,"preview-state.json"),JsonSerializer.Serialize(State,options));
            foreach(var name in new[]{"preview-state.json.bak","migration-report.json","recovery-note.txt"})
                if(File.Exists(Path.Combine(source,name)))Copy(Path.Combine(source,name),Path.Combine(temp,name));
            foreach(var name in new[]{"LegacyOriginals","RecoveryOriginals"})
                if(Directory.Exists(Path.Combine(source,name)))Tree(Path.Combine(source,name),Path.Combine(temp,name));
            _=new Store(temp);
            Directory.Move(temp,destination);
        }
        catch{if(Directory.Exists(temp))Directory.Delete(temp,true);throw;}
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
