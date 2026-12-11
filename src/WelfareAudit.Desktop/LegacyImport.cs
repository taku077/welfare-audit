using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WelfareAudit.Core;

namespace WelfareAudit.Desktop;

// A separate candidate directory, never an in-place upgrade. No network or UI dependency.
public static class LegacyImport
{
    public sealed record ArchivedFile(string RelativePath,string Sha256,long Length);
    public sealed record ImportResult(int Months,int Reports,List<ArchivedFile> Archive,List<string> Warnings);
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    private static readonly string[] NumericAudit={"sfBasic","sfRecognized","saBasic","saRecognized","saExpense","sTerm","sExtra","sOther","sAdjOverride","sPrevEstimate","oMin","ofGross","ofTransit","ofBasic","ofRecognized","ofInsurance","oaGross","oaTransit","oaInsurance","oaExpense","oaBasic","oaRecognized","oAdj","notice","oTerm","oExtra","oOther","oPrevEstimate","oPrevMin","oPrevBefore","oPostRecorded"};
    private static readonly string[] NumericReport={"fGross","fTransit","aGross","aTransit","aInsurance"};
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static bool SameOrBelow(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static void NoLink(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked source paths are not supported");
    }
    private static bool MonthName(string s)=>System.Text.RegularExpressions.Regex.IsMatch(s,@"^(v02-)?[0-9]{4}-[0-9]{2}\.dat$");
    private static bool Owned(string name)=>MonthName(name)||name is "settings-v02.dat" or "settings-caseworker.dat"||
        (name.StartsWith("history-",StringComparison.Ordinal)&&name.EndsWith(".txt",StringComparison.Ordinal))||
        name.StartsWith("diagnostic-",StringComparison.Ordinal);
    private static void Validate(Dictionary<string,string> values,string[] keys)
    {
        foreach(var k in keys)if(values.TryGetValue(k,out var v))
            Audit.ParseYen(v,k is "sAdjOverride" or "oAdj");
    }
    private static void Merge(LocalState state,string month,Dictionary<string,string> values)
    {
        if(!state.Months.TryGetValue(month,out var target))state.Months[month]=target=new();
        foreach(var (key,value) in values)
        {
            if(string.IsNullOrEmpty(value))continue;
            if(target.TryGetValue(key,out var old)&&old!=value)throw new InvalidDataException("Conflicting field in "+month+": "+key);
            target[key]=value;
        }
    }
    private static string Cell(byte[] b,int offset,int size)
    {
        string s=new UnicodeEncoding(false,false,true).GetString(b,offset,size);
        int end=s.IndexOf('\0');if(end<0)throw new InvalidDataException("Unterminated legacy settings");
        return s[..end];
    }
    private static int Int(Dictionary<string,string> s,string key,int lo,int hi)
    {
        var n=Audit.ParseYen(s.GetValueOrDefault(key,""));
        if(n is null||n<lo||n>hi)throw new InvalidDataException("Invalid legacy setting: "+key);
        return (int)n.Value;
    }
    // Reproduce the OLD program's calculation, not a claim of current statutory validity.
    private static (Dictionary<string,string> Settings,string Winter,string Term) OldRates(LegacyStagedMonth m)
    {
        var s=m.RawSettings;int g=Int(s,"GRADE",1,6),z=Int(s,"ZONE",1,6),n=Int(s,"COUNT",1,5);
        Int(s,"SDAY",1,28);
        if(string.IsNullOrWhiteSpace(s["CITY"]))throw new InvalidDataException("Missing legacy city");
        long rent=Int(s,"RENT",0,1000000000);
        long extra=Audit.ParseYen(s["EXADD"])??0;
        int[,] first={{44580,43240,41460,39680,39230,37000},{46460,45060,43200,41350,40880,38560},{49270,47790,45820,43850,43360,40900},{46930,45520,43640,41760,41290,38950},{46460,45060,43200,41350,40880,38560},{39890,38690,37100,35500,35100,33110}};
        int[] ratios={100,87,75,66,59},second={27790,38060,44730,48900,49180};
        int[,] winter={{12780,18140,20620,22270,22890},{9030,12820,14570,15740,16170},{7460,10590,12030,13000,13350},{6790,9630,10950,11820,12150},{4630,6580,7470,8070,8300},{2630,3730,4240,4580,4710}};
        int[,] term={{14500,23640,24360,27410,28560},{13850,22560,23270,26170,27270},{13190,21510,22160,24930,25980},{12550,20450,21080,23720,24710},{11890,19380,19980,22470,23420},{11240,18310,18880,21230,22140}};
        long sum=0;
        for(int i=1;i<=n;i++){int age=Int(s,"AGE"+i,0,120);sum+=first[age<6?0:age<12?1:age<18?2:age<65?3:age<75?4:5,g-1];}
        var d=DateOnly.ParseExact(m.BenefitMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
        int k=d.Year*100+d.Month;
        long sp=(k>=202610&&k<=202709?2500L:1500L)*n+extra;
        long w=d.Month>=(z<=2?10:11)||d.Month<=(z<=4?4:3)?winter[z-1,n-1]:0;
        long t=d.Month!=12?0:d.Year==2025&&g==5&&n==1?11610:term[g-1,n-1];
        string F(long x)=>x.ToString(CultureInfo.InvariantCulture);
        return (new(){["city"]=s["CITY"],["count"]=F(n),["age"]=s["AGE1"],["rent"]=F(rent),["first"]=F((sum*ratios[n-1]+99)/100),["second"]=F(second[n-1]),["special"]=F(sp),["verifiedProfile"]="0"},F(w),F(t));
    }
    // Native appendtrace writes a UTF-16LE BOM followed by versioned UTC headers.
    // Keep the original text, including formula operands and recorded settings.
    private static void ImportHistory(LocalState state,string name,byte[] bytes,List<string> warnings)
    {
        var match=System.Text.RegularExpressions.Regex.Match(name,@"^history-(\d{4}-\d{2})\.txt$");
        if(!match.Success||!DateOnly.TryParseExact(match.Groups[1].Value+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
        {warnings.Add(name+": unknown history filename; archived only.");return;}
        string month=match.Groups[1].Value;
        if(bytes.Length>16*1024*1024||bytes.Length<2||bytes.Length%2!=0||bytes[0]!=0xff||bytes[1]!=0xfe)
        {warnings.Add(name+": unsupported history encoding or size; archived only.");return;}
        string raw;
        try{raw=new UnicodeEncoding(false,true,true).GetString(bytes,2,bytes.Length-2);}
        catch(DecoderFallbackException){warnings.Add(name+": malformed UTF-16; archived only.");return;}
        var headers=System.Text.RegularExpressions.Regex.Matches(raw,@"(?m)^--- v[0-9]+(?:\.[0-9]+)+ (\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}) UTC ---\r?$");
        void Add(string stamp,string body){if(!string.IsNullOrWhiteSpace(body))state.History.Add(new(stamp,month,body));}
        if(headers.Count==0){Add("旧版履歴（記録日時不明）",raw);return;}
        Add("旧版履歴（記録日時不明）",raw[..headers[0].Index]);
        for(int i=0;i<headers.Count;i++)
        {
            var h=headers[i];int end=i+1<headers.Count?headers[i+1].Index:raw.Length;
            string stamp=DateTime.TryParseExact(h.Groups[1].Value,"yyyy/MM/dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var dt)
                ?"旧版 "+dt.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+" UTC":"旧版履歴（記録日時不明）";
            Add(stamp,raw[h.Index..end]);
        }
    }
    // Restore only the selected benefit record and its preceding report record.
    // The original store and legacy backup are read-only; the candidate keeps
    // the pre-restore JSON as its first backup and preserves the original file.
    public static void RestoreMonthCandidate(Store source,string backupFile,string benefitMonth,string destination)
    {
        var root=Path.TrimEndingDirectorySeparator(source.Folder);
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(SameOrBelow(destination,root)||SameOrBelow(root,destination)||Directory.Exists(destination)||File.Exists(destination))
            throw new IOException("復元先は別の新規フォルダーを指定してください。");
        if(!DateOnly.TryParseExact(benefitMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
            throw new InvalidDataException("復元対象月が無効です。");
        string suffix="v02-"+benefitMonth+".dat";
        string name=Path.GetFileName(backupFile);
        if(!name.EndsWith(suffix,StringComparison.Ordinal))throw new InvalidDataException("表示中の支給対象月と一致する旧版バックアップを選択してください。");
        NoLink(backupFile);
        byte[] bytes=File.ReadAllBytes(backupFile);
        var m=LegacyMigration.Stage(suffix,bytes);
        Validate(m.AuditInputs,NumericAudit);Validate(m.ReportInputs,NumericReport);
        foreach(var key in new[]{"fDone","aDone"})
            if(m.ReportInputs[key] is not ("" or "0" or "1"))throw new InvalidDataException("Invalid report completion flag");
        var rate=OldRates(m);
        string parent=Path.GetDirectoryName(destination)??throw new IOException("復元先が無効です。");
        Directory.CreateDirectory(parent);
        string temp=Path.Combine(parent,".welfare-month-"+Guid.NewGuid().ToString("N"));
        try
        {
            source.CopyToNewFolder(temp);
            var candidate=new Store(temp);
            candidate.PreserveRecordedRates();
            // Newer-only manual overrides that would mask the restored legacy
            // record are cleared in the candidate only. Notes are retained.
            foreach(var field in new[]{"sfGross","sfTransit","sfInsurance","saGross","saTransit","saInsurance","sMinOverride","sPrevMin","sPrevOther","oPrevOther","oAdjDetail"})
                candidate.Set(m.BenefitMonth,field,"");
            foreach(var (field,value) in m.AuditInputs)candidate.Set(m.BenefitMonth,field,value);
            foreach(var (field,value) in m.ReportInputs)candidate.Set(m.ReportMonth,field,value);
            candidate.State.RateSnapshots[m.BenefitMonth]=rate.Settings;
            candidate.Set(m.BenefitMonth,"winter",rate.Winter);
            if(string.IsNullOrEmpty(m.AuditInputs["sTerm"]))candidate.Set(m.BenefitMonth,"sTerm",rate.Term);
            var archive=Path.Combine(temp,"RecoveryOriginals","LegacyMonth-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(archive);
            File.WriteAllBytes(Path.Combine(archive,name),bytes);
            var priorBackup=Path.Combine(temp,"preview-state.json.bak");
            if(File.Exists(priorBackup))File.Copy(priorBackup,Path.Combine(archive,"previous-backup.json"),false);
            File.WriteAllText(Path.Combine(archive,"month-recovery.json"),JsonSerializer.Serialize(new{
                m.BenefitMonth,m.ReportMonth,m.Version,m.Sha256,m.UnmappedFields,
                Note="旧版の入力を復元した候補。旧版の基準を再現し、現行法令適合は別途確認。前月報告と後続月の自動参照結果にも影響する場合があります。"
            },Json),new UTF8Encoding(false));
            candidate.State.History.Add(new(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture),m.BenefitMonth,
                "旧版月別バックアップから復元候補を作成。対象月 "+m.BenefitMonth+"／報告月 "+m.ReportMonth+"。元データ・旧版原本・履歴は保持。"));
            candidate.Save();
            Directory.Move(temp,destination);
        }
        catch{if(Directory.Exists(temp))Directory.Delete(temp,true);throw;}
    }

    public static ImportResult CreateCandidate(string source,string destination)
    {
        source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(SameOrBelow(destination,source)||SameOrBelow(source,destination)||Directory.Exists(destination)||File.Exists(destination))
            throw new IOException("Import requires a new separate destination");
        NoLink(source);
        string parent=Path.GetDirectoryName(destination)??throw new IOException("Missing destination parent");
        Directory.CreateDirectory(parent);
        string temp=Path.Combine(parent,".welfare-import-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store=new Store(temp);
            var warnings=new List<string>();
            var archive=new List<ArchivedFile>();
            var months=new SortedDictionary<string,LegacyStagedMonth>(StringComparer.Ordinal);
            void Preserve(string file,string relative,bool active)
            {
                NoLink(file);
                var bytes=File.ReadAllBytes(file);
                var output=Path.Combine(temp,"LegacyOriginals",relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}
                archive.Add(new(relative,Hash(bytes),bytes.LongLength));
                if(!active)return;
                string name=Path.GetFileName(file);
                if(MonthName(name))
                {
                    var m=LegacyMigration.Stage(name,bytes);
                    if(!months.TryAdd(m.BenefitMonth,m))throw new InvalidDataException("Multiple records for "+m.BenefitMonth+"; no automatic selection");
                }
                else if(name.StartsWith("history-",StringComparison.Ordinal))ImportHistory(store.State,name,bytes,warnings);
                else if(name=="settings-caseworker.dat")
                {
                    if(bytes.Length!=160)throw new InvalidDataException("Invalid caseworker file length");
                    store.State.Settings["worker"]=Cell(bytes,0,160);
                }
                else if(name=="settings-v02.dat")
                {
                    if(bytes.Length!=16+12*160||Cell(bytes,0,16)!="WAS02")throw new InvalidDataException("Invalid legacy global settings");
                    warnings.Add("Global settings preserved as original bytes; not assumed to be historical or future rates.");
                }
            }
            foreach(var file in Directory.EnumerateFiles(source).OrderBy(x=>x,StringComparer.Ordinal))
                if(Owned(Path.GetFileName(file)))Preserve(file,Path.GetFileName(file),true);
            var backup=Path.Combine(source,"Backup");
            if(Directory.Exists(backup))
            {
                NoLink(backup);
                foreach(var file in Directory.EnumerateFiles(backup).OrderBy(x=>x,StringComparer.Ordinal))
                    if(!file.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase))Preserve(file,Path.Combine("Backup",Path.GetFileName(file)),false);
                if(Directory.EnumerateDirectories(backup).Any())warnings.Add("Nested backup directories were not imported.");
            }
            if(months.Count==0)throw new InvalidDataException("No supported monthly records");
            foreach(var m in months.Values)
            {
                Validate(m.AuditInputs,NumericAudit);Validate(m.ReportInputs,NumericReport);
                foreach(var key in new[]{"fDone","aDone"})
                    if(m.ReportInputs[key] is not ("" or "0" or "1"))throw new InvalidDataException("Invalid report completion flag");
                Merge(store.State,m.BenefitMonth,m.AuditInputs);
                Merge(store.State,m.ReportMonth,m.ReportInputs);
                if(m.RawSettings.Count!=0)
                {
                    var rate=OldRates(m);
                    store.State.RateSnapshots[m.BenefitMonth]=rate.Settings;
                    store.Set(m.BenefitMonth,"winter",rate.Winter);
                    if(string.IsNullOrEmpty(m.AuditInputs["sTerm"]))store.Set(m.BenefitMonth,"sTerm",rate.Term);
                }
                else warnings.Add(m.BenefitMonth+": WLT01 has no historical settings; minimum remains unresolved.");
                foreach(var field in m.UnmappedFields.Where(x=>!string.IsNullOrEmpty(x.Value)))
                    warnings.Add(m.BenefitMonth+": "+field.Key+" preserved in original record; not activated.");
                store.State.History.Add(new("旧版移行",m.BenefitMonth,"旧版 "+m.Version+" の入力を移行候補として保存。元の履歴・バックアップは LegacyOriginals に保持。法令基準・全項目の等価性は未確認。"));
            }
            warnings.Add("Candidate only: readable legacy history is included with original UTC labels; all originals and backups are archived. Backups are not activated. Rates reproduce the old calculation, not verified statutory amounts. Review before production use.");
            var result=new ImportResult(months.Count,months.Values.Count(m=>m.ReportInputs.Values.Any(v=>v!=""&&v!="0")),archive,warnings);
            store.Save();
            File.WriteAllText(Path.Combine(temp,"migration-report.json"),JsonSerializer.Serialize(result,Json),new UTF8Encoding(false));
            // Never replace a pre-existing destination, even if it appeared during import.
            Directory.Move(temp,destination);
            return result;
        }
        catch
        {
            if(Directory.Exists(temp))Directory.Delete(temp,true);
            throw;
        }
    }
}
