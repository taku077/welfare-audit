using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace WelfareAudit.Desktop;

public sealed class LocalState
{
    public int Schema { get; set; } = 1;
    public Dictionary<string,string> Settings { get; set; } = new();
    public Dictionary<string,Dictionary<string,string>> Months { get; set; } = new();
    public List<HistoryItem> History { get; set; } = new();
    // Durable provisional audit record: frequent autosaves keep the actual input
    // and the original-to-latest change together without appending a history row.
    public HistoryItem? PendingEdit { get; set; }

    public Dictionary<string,Dictionary<string,string>> RateSnapshots { get; set; } = new();
    public string RateDefaultsMonth { get; set; } = "";
}
public sealed record HistoryChange(string Scope,string Month,string Field,string Label,string Before,string After);
public sealed record HistoryItem(string Timestamp,string Month,string Description)
{
    // Optional fields keep every previously saved JSON history entry readable.
    public List<HistoryChange>? Changes { get; init; }
    public string? CalculationSummary { get; init; }
}
public sealed record HistoryPreview(long Id,string Timestamp,string Description,int Length);
public sealed class Store
{
    public string Folder { get; private set; }
    private string? folderId;
    private bool hadData;
    public bool UsesDatabase { get; }
    private long databaseRevision;
    public string PathName => Path.Combine(Folder,UsesDatabase?HistoryDatabase.FileName:"preview-state.json");
    public static bool HasStore(string folder)=>File.Exists(Path.Combine(folder,"preview-state.json"))||File.Exists(Path.Combine(folder,HistoryDatabase.FileName));
    public int HistoryCount(string month)=>UsesDatabase?HistoryDatabase.Count(PathName,month):State.History.Count(x=>x.Month==month);
    public List<HistoryItem> HistoryPage(string month,int skip,int limit)=>UsesDatabase?
        HistoryDatabase.Page(PathName,month,skip,limit):State.History.AsEnumerable().Reverse().Where(x=>x.Month==month).Skip(skip).Take(limit).ToList();
    public const int HistoryPreviewLimit=180,HistoryDetailLimit=2000;
    public List<HistoryPreview> HistoryPreviews(string month,int skip,int limit)
    {
        if(UsesDatabase)return HistoryDatabase.Previews(PathName,month,skip,limit);
        var result=new List<HistoryPreview>(limit);
        for(int i=State.History.Count-1;i>=0&&result.Count<limit;i--){
            var entry=State.History[i];
            if(entry.Month!=month)continue;
            if(skip>0){skip--;continue;}
            string body=entry.Description;
            result.Add(new(i,entry.Timestamp,body[..Math.Min(body.Length,HistoryPreviewLimit)],body.Length));
        }
        return result;
    }
    public string HistoryDetail(long id,string month,int offset)
    {
        if(UsesDatabase)return HistoryDatabase.Detail(PathName,id,month,offset);
        if(id<0||id>=State.History.Count||State.History[(int)id].Month!=month)throw new IOException("履歴が見つかりません。");
        string body=State.History[(int)id].Description;
        return body.Substring(Math.Min(offset,body.Length),Math.Min(HistoryDetailLimit,Math.Max(0,body.Length-offset)));
    }
    public LocalState State { get; }
    private readonly JsonSerializerOptions options = new(){WriteIndented=true,DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull};
    private readonly Dictionary<(string Scope,string Month,string Field),HistoryChange> pendingChanges=new();
    public List<HistoryChange> PendingChanges()=>pendingChanges.Values.ToList();
    private void Track(string scope,string month,string field,string label,string before,string after)
    {
        var key=(scope,month,field);
        if(pendingChanges.TryGetValue(key,out var previous))before=previous.Before;
        if(before==after){pendingChanges.Remove(key);return;}
        pendingChanges[key]=new HistoryChange(scope,month,field,label,before,after);
    }
    public string? LastCalculationSummary(string month)
    {
        if(UsesDatabase)return HistoryDatabase.LastSummary(PathName,month);
        for(int i=State.History.Count-1;i>=0;i--)
        {
            var entry=State.History[i];
            if(entry.Month!=month)continue;
            if(entry.CalculationSummary is not null)return entry.CalculationSummary;
            if(entry.Changes is null&&entry.Description.StartsWith("最低生活費 ",StringComparison.Ordinal))return entry.Description;
        }
        return null;
    }
    public Store(string folder)
    {
        Folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        UsesDatabase=File.Exists(Path.Combine(Folder,HistoryDatabase.FileName));
        if(UsesDatabase&&File.Exists(Path.Combine(Folder,"preview-state.json")))throw new InvalidDataException("異なる形式の保存データが同じフォルダーにあります。自動選択しません。");
        folderId=DirectoryId(Folder);hadData=File.Exists(PathName);
        if(UsesDatabase){var loaded=HistoryDatabase.Load(PathName);State=loaded.State;databaseRevision=loaded.Revision;}
        else State=File.Exists(PathName)
            ? JsonSerializer.Deserialize<LocalState>(File.ReadAllText(PathName),options) ?? throw new InvalidDataException("保存データを読み込めません")
            : new LocalState();
        if(State.Schema!=1 || State.Settings is null || State.Months is null || State.History is null || State.RateSnapshots is null || State.RateDefaultsMonth is null) throw new InvalidDataException("未対応の保存形式です。元のファイルは変更していません。");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryFileId
    {
        public ulong VolumeSerial,IdLow,IdHigh;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out DirectoryFileId value,uint size);
    private static string? DirectoryId(string path)
    {
        if(!OperatingSystem.IsWindows()||!Directory.Exists(path))return null;
        using var handle=CreateFileW(path,0,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        if(handle.IsInvalid||!GetFileInformationByHandleEx(handle,18,out var id,(uint)Marshal.SizeOf<DirectoryFileId>()))return null;
        return $"{id.VolumeSerial:X16}:{id.IdLow:X16}:{id.IdHigh:X16}";
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdDescriptor
    {
        public uint Size;
        public int Type;
        public ulong Low,High;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volume,ref FileIdDescriptor id,uint access,uint share,IntPtr security,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,System.Text.StringBuilder path,uint length,uint flags);
    private static string? FindById(string oldPath,string id)
    {
        if(!OperatingSystem.IsWindows())return null;
        var fields=id.Split(':');
        if(fields.Length!=3||!ulong.TryParse(fields[1],System.Globalization.NumberStyles.HexNumber,null,out var low)||
            !ulong.TryParse(fields[2],System.Globalization.NumberStyles.HexNumber,null,out var high))return null;
        var root=Path.GetPathRoot(oldPath);
        if(root is null||root.Length!=3||root[1]!=':')return null;
        using var volume=CreateFileW(root,0,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        if(volume.IsInvalid)return null;
        // NTFS uses the 64-bit identifier; ReFS uses the extended identifier.
        foreach(var type in high==0?new[]{0,2}:new[]{2})
        {
            var descriptor=new FileIdDescriptor{Size=(uint)Marshal.SizeOf<FileIdDescriptor>(),Type=type,Low=low,High=high};
            using var handle=OpenFileById(volume,ref descriptor,0,7,IntPtr.Zero,0x02000000);
            if(handle.IsInvalid)continue;
            var buffer=new System.Text.StringBuilder(32768);
            var length=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
            if(length==0||length>=buffer.Capacity)continue;
            var path=buffer.ToString();
            if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
            else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
            if(Directory.Exists(path)&&DirectoryId(path)==id&&HasStore(path))
                return Path.TrimEndingDirectorySeparator(path);
        }
        return null;
    }
    private static string? RenamedFolder(string oldPath,string id)
    {
        var direct=FindById(oldPath,id);
        if(direct is not null)return direct;
        var parent=Path.GetDirectoryName(oldPath);
        if(parent is null||!Directory.Exists(parent))return null;
        try
        {
            var matches=Directory.EnumerateDirectories(parent).Where(d=>DirectoryId(d)==id&&HasStore(d)).Take(2).ToArray();
            return matches.Length==1?matches[0]:null;
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    private sealed record LocationIdentity(string Path,string Id);
    private static LocationIdentity? ReadIdentity(string preferenceFile)
    {
        try{return JsonSerializer.Deserialize<LocationIdentity>(File.ReadAllText(preferenceFile+".identity.json"));}
        catch(IOException){return null;}catch(JsonException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    public static string ResolveFolder(string defaultFolder,string? preferenceFile)
    {
        if(preferenceFile is null||!File.Exists(preferenceFile))return defaultFolder;
        var selected=File.ReadAllText(preferenceFile).Trim();
        if(!Path.IsPathFullyQualified(selected))throw new InvalidDataException("保存先の設定が無効です。");
        var identity=ReadIdentity(preferenceFile);
        string? expected=identity is not null&&identity.Path.Equals(selected,StringComparison.OrdinalIgnoreCase)?identity.Id:null;
        if(HasStore(selected)&&(expected is null||DirectoryId(selected)==expected))
        {
            if(expected is null)RememberFolder(preferenceFile,selected);
            return selected;
        }
        var renamed=expected is null?null:RenamedFolder(selected,expected);
        if(renamed is not null){RememberFolder(preferenceFile,renamed);return renamed;}
        throw new InvalidDataException("設定された保存先にアクセスできません。元のデータを保護するため保存先を再選択してください。");
    }
    private static void WriteAtomic(string path,string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using(var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(false),1024,true)){writer.Write(content);writer.Flush();}
                stream.Flush(true);
            }
            if(File.Exists(path))File.Replace(temp,path,path+".bak");
            else File.Move(temp,path);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static void RememberFolder(string preferenceFile,string folder)
    {
        folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(!HasStore(folder))throw new IOException("保存データがありません。");
        _=new Store(folder);
        var id=DirectoryId(folder);
        if(id is not null)WriteAtomic(preferenceFile+".identity.json",JsonSerializer.Serialize(new LocationIdentity(folder,id)));
        WriteAtomic(preferenceFile,folder);
    }
    public bool RefreshFolder()
    {
        if(Directory.Exists(Folder)&&(folderId is null||DirectoryId(Folder)==folderId))
        {
            if(hadData&&!File.Exists(PathName))throw new IOException("保存ファイルが見つかりません。元のデータを確認してください。");
            return false;
        }
        if(folderId is null&&!hadData&&!Directory.Exists(Folder))return false;
        var renamed=folderId is null?null:RenamedFolder(Folder,folderId);
        if(renamed is null)throw new IOException("保存先を確認できません。元のデータを保護するため保存を中止しました。");
        Folder=renamed;return true;
    }
    public string Get(string month,string field) => State.Months.TryGetValue(month,out var data)&&data.TryGetValue(field,out var s)?s:"";
    public void Set(string month,string field,string value,string? label=null)
    {
        string before=Get(month,field);
        if(!State.Months.TryGetValue(month,out var data)) State.Months[month]=data=new();
        data[field]=value;
        Track("月別入力",month,field,label??field,before,value);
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
    public void SetRateInput(string month,string field,string value,string? label=null)
    {
        var before=SettingForMonth(month,field);
        if(!IsRateKey(field)){State.Settings[field]=value;Track("共通設定",month,field,label??field,before,value);return;}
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
        Track("月別基準",month,field,label??field,before,value);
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
        if(File.Exists(Path.Combine(source,HistoryDatabase.FileName)))
        {
            string stage=destination+".restore-"+Guid.NewGuid().ToString("N");
            try
            {
                var live=new Store(source);
                live.CopyToNewFolder(stage);
                var current=Path.Combine(stage,HistoryDatabase.FileName);
                var archive=Path.Combine(stage,"RecoveryOriginals","SQLite-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(archive);
                HistoryDatabase.CopyDatabase(current,Path.Combine(archive,"previous-current.sqlite3"));
                // Before the first SQLite save, the most recent previous state
                // is the original JSON backup. Retain it and the current DB.
                var legacyBackup=Path.Combine(stage,"MigrationOriginals","preview-state.json.bak");
                if(HistoryDatabase.IsUneditedMigration(current)&&File.Exists(legacyBackup))
                {
                    CheckLink(legacyBackup);
                    string replacement=Path.Combine(stage,".restored-"+Guid.NewGuid().ToString("N")+".sqlite3");
                    HistoryDatabase.Migrate(legacyBackup,replacement);
                    File.Move(replacement,current,true);
                }
                else HistoryDatabase.RestorePrevious(current);
                _=new Store(stage);
                File.WriteAllText(Path.Combine(stage,"recovery-note.txt"),
                    "直前の保存状態を別フォルダーに復元しました。元の保存先は変更していません。復元前の全履歴は RecoveryOriginals に保全されています。");
                Directory.Move(stage,destination);
            }
            finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
            return;
        }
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
        RefreshFolder();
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
            if(UsesDatabase)HistoryDatabase.CopyDatabase(PathName,Path.Combine(temp,HistoryDatabase.FileName));
            else if(File.Exists(PathName))Copy(PathName,Path.Combine(temp,"preview-state.json"));
            else File.WriteAllText(Path.Combine(temp,"preview-state.json"),JsonSerializer.Serialize(State,options));
            foreach(var name in new[]{"preview-state.json.bak","migration-report.json","recovery-note.txt"})
                if(File.Exists(Path.Combine(source,name)))Copy(Path.Combine(source,name),Path.Combine(temp,name));
            foreach(var name in new[]{"LegacyOriginals","RecoveryOriginals","MigrationOriginals"})
                if(Directory.Exists(Path.Combine(source,name)))Tree(Path.Combine(source,name),Path.Combine(temp,name));
            _=new Store(temp);
            Directory.Move(temp,destination);
        }
        catch{if(Directory.Exists(temp))Directory.Delete(temp,true);throw;}
    }
    // Explicit test candidate only; the original folder and preference are never changed.
    public static void CreateDatabaseCandidate(string source,string destination)
    {
        var store=new Store(source);
        if(store.UsesDatabase||!File.Exists(store.PathName))throw new IOException("JSON形式の移行元を指定してください。");
        destination=Path.GetFullPath(destination);
        if(Directory.Exists(destination)||File.Exists(destination))throw new IOException("移行先は新規フォルダーを指定してください。");
        var temp=destination+".candidate-"+Guid.NewGuid().ToString("N");
        try
        {
            store.CopyToNewFolder(temp);
            var original=Path.Combine(temp,"preview-state.json");
            HistoryDatabase.Migrate(original,Path.Combine(temp,HistoryDatabase.FileName));
            var archive=Path.Combine(temp,"MigrationOriginals");
            Directory.CreateDirectory(archive);
            foreach(var name in new[]{"preview-state.json","preview-state.json.bak"})
                if(File.Exists(Path.Combine(temp,name)))File.Move(Path.Combine(temp,name),Path.Combine(archive,name));
            _=new Store(temp);
            Directory.Move(temp,destination);
        }
        finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
    }
    // Normal startup uses SQLite. Existing JSON remains in its original folder.
    // A verified sibling candidate is selected only after migration succeeds.
    public static Store OpenForNormalUse(string folder,string preferenceFile)
    {
        folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string json=Path.Combine(folder,"preview-state.json");
        string database=Path.Combine(folder,HistoryDatabase.FileName);
        if(File.Exists(database))return new Store(folder);
        if(File.Exists(json))
        {
            // Prevent writes/replacement of the original JSON during candidate creation
            // and preference publication on Windows.
            using var original=File.OpenRead(json);
            string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
            var parent=Path.GetDirectoryName(folder)??throw new IOException("保存先の親フォルダーが見つかりません。");
            var destination=Path.Combine(parent,"WelfareAudit-SQLite-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")[..8]);
            CreateDatabaseCandidate(folder,destination);
            var candidate=new Store(destination);
            if(HistoryDatabase.Hash(Path.Combine(destination,"MigrationOriginals","preview-state.json"))!=hash)
                throw new IOException("移行元の照合に失敗しました。元の保存先は変更していません。");
            RememberFolder(preferenceFile,destination);
            return candidate;
        }
        if(File.Exists(json+".bak"))throw new IOException("保存データが見つかりません。バックアップがあるため新規作成を中止しました。");
        Directory.CreateDirectory(folder);
        HistoryDatabase.CreateEmpty(database);
        var created=new Store(folder);
        RememberFolder(preferenceFile,folder);
        return created;
    }
    public void Save()
    {
        RefreshFolder();
        if(!hadData&&folderId is null)Directory.CreateDirectory(Folder);
        folderId??=DirectoryId(Folder);
        if(UsesDatabase){databaseRevision=HistoryDatabase.SaveState(PathName,State,databaseRevision);State.History.Clear();pendingChanges.Clear();hadData=true;return;}
        string temp=PathName+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(stream,State,options);
            stream.Flush(true);
        }
        if(File.Exists(PathName)) File.Replace(temp,PathName,PathName+".bak");
        else File.Move(temp,PathName);
        hadData=true;
        pendingChanges.Clear();
    }
}
