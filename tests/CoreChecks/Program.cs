using System.Text;
using WelfareAudit.Core;
// Child process deliberately killed by the parent while the real save transaction is open.
if(args.Length==3&&args[0]=="--crash-save-fixture")
{
    var loaded=WelfareAudit.Desktop.HistoryDatabase.Load(args[1]);
    loaded.State.Months["2026-12"]["notice"]="999999";
    // Force several pages of data into the transaction, not just a tiny update.
    for(int i=0;i<512;i++)
        loaded.State.History.Add(new("2032-03-01 12:00:00","2026-12",new string('X',8192)));
    WelfareAudit.Desktop.HistoryDatabase.SaveState(args[1],loaded.State,loaded.Revision,()=>{
        File.WriteAllText(args[2],"ready");
        System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
    });
    throw new Exception("Crash fixture should have been terminated");
}
int checks=0;
void Eq<T>(T expected,T actual) { if(!EqualityComparer<T>.Default.Equals(expected,actual)) throw new Exception($"Expected {expected}, got {actual}"); checks++; }
void Reject(Action a) { try { a(); } catch(FormatException) { checks++; return; } catch(InvalidDataException) { checks++; return; } throw new Exception("Expected rejection"); }
// All amounts and dates below are artificial test fixtures, not actual records.
Eq<long?>(null,Audit.ParseYen(""));
Eq<long?>(0,Audit.ParseYen("0"));
Eq<long?>(12345,Audit.ParseYen("１２,３４５"));
Eq<long?>(-724,Audit.ParseYen("−724",true));
Reject(()=>Audit.ParseYen("-1")); Reject(()=>Audit.ParseYen("12,34")); Reject(()=>Audit.ParseYen("1.2"));
Eq(15199L,Audit.BasicDeductionLegacy(15199)); Eq(15200L,Audit.BasicDeductionLegacy(15200));
Eq(15600L,Audit.BasicDeductionLegacy(19000)); Eq(16000L,Audit.BasicDeductionLegacy(23000));
// MHLW vice-minister notice, section 8(3)(4), Appendix "Basic deduction table (monthly)".
// https://www.mhlw.go.jp/web/t_doc?dataId=00ta8431&dataType=1
// First earner only: check each published interval independently at both endpoints.
var firstEarnerTable=new (long Lo,long Hi,long Deduction)[]{
    (15200,18999,15200),(19000,22999,15600),(23000,26999,16000),
    (27000,30999,16400),(31000,34999,16800),(35000,38999,17200),
    (39000,42999,17600),(43000,46999,18000),(47000,50999,18400),
    (51000,54999,18800),(55000,58999,19200),(59000,62999,19600),
    (63000,66999,20000),(67000,70999,20400),(71000,74999,20800),
    (75000,78999,21200),(79000,82999,21600),(83000,86999,22000),
    (87000,90999,22400),(91000,94999,22800),(95000,98999,23200),
    (99000,102999,23600),(103000,106999,24000),(107000,110999,24400),
    (111000,114999,24800),(115000,118999,25200),(119000,122999,25600),
    (123000,126999,26000),(127000,130999,26400),(131000,134999,26800),
    (135000,138999,27200),(139000,142999,27600),(143000,146999,28000),
    (147000,150999,28400),(151000,154999,28800),(155000,158999,29200),
    (159000,162999,29600),(163000,166999,30000),(167000,170999,30400),
    (171000,174999,30800),(175000,178999,31200),(179000,182999,31600),
    (183000,186999,32000),(187000,190999,32400),(191000,194999,32800),
    (195000,198999,33200),(199000,202999,33600),(203000,206999,34000),
    (207000,210999,34400),(211000,214999,34800),(215000,218999,35200),
    (219000,222999,35600),(223000,226999,36000),(227000,230999,36400),
    (231000,234999,36800),(235000,238999,37200)
};
foreach(var (lo,hi,deduction) in firstEarnerTable){
    Eq(deduction,Audit.BasicDeductionLegacy(lo));
    Eq(deduction,Audit.BasicDeductionLegacy(hi));
}
foreach(long income in new long[]{0,1,14999,15000,15001,15199})Eq(income,Audit.BasicDeductionLegacy(income));
Eq<long?>(17600,Audit.Recognize(new(40500,Transit:2000),false).Basic);
Eq<long?>(20900,Audit.Recognize(new(40500,Transit:2000),false).Amount);
Eq<long?>(21900,Audit.Recognize(new(41700,Transit:2000,Insurance:200),true).Amount);
Eq<long?>(null,Audit.Recognize(new(null),false).Amount);
Eq<long?>(0,Audit.Recognize(new(0),false).Amount);
// The municipal forecast form explicitly subtracts item ④ employment insurance; other expenses remain actual-only.
Eq<long?>(6700,Audit.Recognize(new(24000,1300,16000),false).Amount);
Eq<long?>(6700,Audit.Recognize(new(24000,1300,16000,0,300),false).Amount);
Eq<long?>(6000,Audit.Recognize(new(24000,1300,16000,700,300),false).Amount);
Eq<long?>(5700,Audit.Recognize(new(24000,1300,16000,700,300),true).Amount);
Eq<long?>(123,Audit.Recognize(new(null,RecognitionOverride:123),false).Amount);
Eq<Audit.Settlement?>(null,Audit.Reconcile(null,17000,18000));
Eq(new Audit.Settlement(94000,92100,-1900),Audit.Reconcile(112000,17000,18900,1000)!);
Eq(new Audit.Settlement(94000,96000,2000),Audit.Reconcile(112000,17000,15000,1000)!);
Eq(new Audit.Settlement(0,2000,2000),Audit.Reconcile(12000,13000,10000)!);
Eq<Audit.Payment?>(null,Audit.Calculate(null,21000));
Eq<Audit.Payment?>(null,Audit.Calculate(120000,null));
Eq(new Audit.Payment(99000,97100,109400,12300,0),Audit.Calculate(120000,21000,-1900,0,12300)!);
Eq(new Audit.Payment(99000,99000,99000,0,0),Audit.Calculate(120000,21000)!);
Eq(0L,Audit.Calculate(12000,23000)!.Total);
Eq<long?>(null,Audit.Difference(1000,null)); Eq<long?>(500,Audit.Difference(2000,1500));
var m=Audit.ReportMonths(new DateOnly(2032,1,1));
Eq(new DateOnly(2031,12,1),m.Report); Eq(new DateOnly(2031,11,1),m.ForecastWork);
Eq(new DateOnly(2031,12,31),m.ForecastPay); Eq(new DateOnly(2031,10,1),m.ActualWork);
Eq(new DateOnly(2031,11,30),m.ActualPay);
Eq(new DateOnly(2032,2,29),Audit.ReportMonths(new DateOnly(2032,3,1)).ForecastPay);
// Rate-profile checks use artificial rent and dates, never actual user records.
var winterProfile=Audit.SingleAdultGrade31VI(new DateOnly(2026,12,1),1,45,30000)!;
Eq(41290L,winterProfile.First);Eq(27790L,winterProfile.Second);Eq(2500L,winterProfile.Special);
Eq(0L,winterProfile.Transitional);Eq(2630L,winterProfile.Winter);Eq(11890L,winterProfile.Term);
Eq(104210L,winterProfile.Minimum);
Eq(101580L,Audit.SingleAdultGrade31VI(new DateOnly(2026,10,1),1,45,30000)!.Minimum);
Eq(104210L,Audit.SingleAdultGrade31VI(new DateOnly(2026,11,1),1,45,30000)!.Minimum);
Eq(104210L,Audit.SingleAdultGrade31VI(new DateOnly(2027,3,1),1,45,30000)!.Minimum);
Eq(101580L,Audit.SingleAdultGrade31VI(new DateOnly(2027,4,1),1,45,30000)!.Minimum);
Eq(0L,Audit.SingleAdultGrade31VI(new DateOnly(2027,9,1),1,45,30000)!.Term);
Eq<Audit.VerifiedMinimum?>(null,Audit.SingleAdultGrade31VI(new DateOnly(2026,9,1),1,45,30000));
Eq<Audit.VerifiedMinimum?>(null,Audit.SingleAdultGrade31VI(new DateOnly(2027,10,1),1,45,30000));
Eq<Audit.VerifiedMinimum?>(null,Audit.SingleAdultGrade31VI(new DateOnly(2026,12,1),2,45,30000));
Eq<Audit.VerifiedMinimum?>(null,Audit.SingleAdultGrade31VI(new DateOnly(2026,12,1),1,65,30000));
Eq<Audit.VerifiedMinimum?>(null,Audit.SingleAdultGrade31VI(new DateOnly(2026,12,1),1,45,null));
Eq(65,LegacyReader.FieldNames.Length);
foreach(var (magic,count) in new[]{("WAV17",65),("WAV16",59),("WAV09",53),("WAV05",46),("WAV02",38)})
{
    var bytes=new byte[32+(12+count)*160];
    void Put(int offset,string s)=>Encoding.Unicode.GetBytes(s).CopyTo(bytes,offset);
    Put(0,magic); Put(16,"WAS02"); Put(32,"架空市"); Put(32+(12+1)*160,"34567");
    var result=LegacyReader.Decode(bytes);
    Eq(magic,result.Version); Eq("架空市",result.Settings[0]); Eq("34567",result.Fields[1]); Eq("",result.Fields[2]);
    Eq(65,result.Fields.Length);
    if(count<65) Eq("",result.Fields[count]);
    Reject(()=>LegacyReader.Decode(bytes[..^1]));
}
Reject(()=>LegacyReader.Decode(new byte[32]));
// Exact native record layout and staging, with deliberately synthetic data only.
byte[] LegacyFixture(string version,int fieldCount)
{
    var bytes=new byte[32+(12+fieldCount)*160];
    void Put(int offset,string value)=>Encoding.Unicode.GetBytes(value).CopyTo(bytes,offset);
    Put(0,version);Put(16,"WAS02");
    for(int i=0;i<12;i++)Put(32+i*160,"S"+i);
    for(int i=0;i<fieldCount;i++)Put(32+(12+i)*160,"F"+i);
    return bytes;
}
foreach(var (version,count) in new[]{("WAV17",65),("WAV16",59),("WAV09",53),("WAV05",46),("WAV02",38)})
{
    var raw=LegacyFixture(version,count);
    var staged=LegacyMigration.Stage("v02-2032-01.dat",raw);
    Eq("2032-01",staged.BenefitMonth);Eq("2031-12",staged.ReportMonth);
    Eq(version,staged.Version);Eq(true,raw.SequenceEqual(staged.Original));
    Eq(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)),staged.Sha256);
    Eq(65,staged.RawFields.Count);Eq(12,staged.RawSettings.Count);
    Eq("S9",staged.RawSettings["RENT"]);
    Eq("F1",staged.ReportInputs["fGross"]);Eq("F6",staged.ReportInputs["aGross"]);
    Eq("F31",staged.AuditInputs["notice"]);Eq("F17",staged.AuditInputs["sAdjOverride"]);
    Eq("F12",staged.UnmappedFields["MIN"]); // Inactive legacy minimum must not become an active override.
    Eq(count>58?"F58":"",staged.AuditInputs["ofInsurance"]);
    Eq(count>61?"F61":"",staged.ReportInputs["aWorker"]);
    Eq(count>64?"F64":"",staged.ReportInputs["fTrips"]);
    for(int i=0;i<count;i++)Eq("F"+i,staged.RawFields[LegacyReader.FieldNames[i]]);
    Reject(()=>LegacyMigration.Stage("v02-2032-13.dat",raw));
    Reject(()=>LegacyMigration.Stage("backup.dat",raw));
    Reject(()=>LegacyMigration.Stage("2032-01.dat",raw));
}
var wlt=new byte[16+11*80];
Encoding.Unicode.GetBytes("WLT01").CopyTo(wlt,0);
for(int i=0;i<11;i++)Encoding.Unicode.GetBytes("L"+i).CopyTo(wlt,16+i*80);
var old=LegacyMigration.Stage("2032-01.dat",wlt);
Eq("WLT01",old.Version);Eq(0,old.RawSettings.Count);Eq("L10",old.AuditInputs["notice"]);
Eq("L5",old.ReportInputs["fDate"]);Eq("L8",old.ReportInputs["aDate"]);
Eq("L0",old.UnmappedFields["MIN"]);Eq("2031-12",old.ReportMonth);
Eq(true,wlt.SequenceEqual(old.Original));Reject(()=>LegacyReader.Decode(wlt[..^1]));
Reject(()=>LegacyMigration.Stage("v02-2032-01.dat",wlt));
// End-to-end candidate creation, using actual Store and original native byte layout.
var migrationRoot=Path.Combine(Path.GetTempPath(),"welfare-migration-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(migrationRoot);
try
{
    string source=Path.Combine(migrationRoot,"old"),destination=Path.Combine(migrationRoot,"candidate");
    Directory.CreateDirectory(source);
    byte[] Record(string gross,string rent,string worker)
    {
        var bytes=new byte[32+(12+65)*160];
        void Put(int offset,string v)=>Encoding.Unicode.GetBytes(v).CopyTo(bytes,offset);
        Put(0,"WAV17");Put(16,"WAS02");
        string[] settings={"架空市","5","6","1","45","","","","",rent,"5","0"};
        for(int i=0;i<settings.Length;i++)Put(32+i*160,settings[i]);
        foreach(var (k,v) in new[]{("FG",gross),("FT","1500"),("FCHECK","1"),("FWORKER",worker),("FD","2032/01/10"),("AG","26000"),("AI","200"),("GP","100000"),("ADJ","-100"),("GFIRST","44000")})
            Put(32+(12+Array.IndexOf(LegacyReader.FieldNames,k))*160,v);
        return bytes;
    }
    var dec=Record("25000","30000","架空担当A");
    var jan=Record("27000","31000","架空担当B");
    File.WriteAllBytes(Path.Combine(source,"v02-2026-12.dat"),dec);
    File.WriteAllBytes(Path.Combine(source,"v02-2027-01.dat"),jan);
    string historyText="\r\n--- v0.20.0 2026/12/01 01:02:03 UTC ---\r\n架空の旧履歴・計算式 A\r\n\r\n--- v0.20.0 2026/12/02 04:05:06 UTC ---\r\n架空の旧履歴・計算式 B";
    var history=Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(historyText)).ToArray();
    File.WriteAllBytes(Path.Combine(source,"history-2026-12.txt"),history);
    Directory.CreateDirectory(Path.Combine(source,"Backup"));
    File.WriteAllBytes(Path.Combine(source,"Backup","20261201-v02-2026-12.dat"),dec);
    var workerBytes=new byte[160];Encoding.Unicode.GetBytes("架空担当C").CopyTo(workerBytes,0);
    File.WriteAllBytes(Path.Combine(source,"settings-caseworker.dat"),workerBytes);
    var result=WelfareAudit.Desktop.LegacyImport.CreateCandidate(source,destination);
    Eq(2,result.Months);Eq(2,result.Reports);Eq(5,result.Archive.Count);
    Eq(true,File.Exists(Path.Combine(destination,"migration-report.json")));
    var imported=new WelfareAudit.Desktop.Store(destination);
    Eq("25000",imported.Get("2026-11","fGross"));Eq("27000",imported.Get("2026-12","fGross"));
    Eq("架空担当A",imported.Get("2026-11","fWorker"));Eq("架空担当B",imported.Get("2026-12","fWorker"));
    Eq("架空担当C",imported.Setting("worker"));Eq("100000",imported.Get("2026-12","notice"));
    Eq("-100",imported.Get("2027-01","sAdjOverride"));Eq("11890",imported.Get("2026-12","sTerm"));
    Eq("0",imported.Get("2027-01","sTerm"));Eq("2630",imported.Get("2026-12","winter"));
    Eq("41290",imported.SettingForMonth("2026-12","first"));Eq("27790",imported.SettingForMonth("2026-12","second"));
    Eq("2500",imported.SettingForMonth("2026-12","special"));Eq("30000",imported.SettingForMonth("2026-12","rent"));
    Eq("31000",imported.SettingForMonth("2027-01","rent"));
    Eq(true,result.Warnings.Any(x=>x.Contains("GFIRST")));
    var entries=imported.State.History.Where(x=>x.Timestamp.StartsWith("旧版 ")).ToArray();
    Eq(2,entries.Length);Eq("旧版 2026-12-01 01:02:03 UTC",entries[0].Timestamp);
    Eq("旧版 2026-12-02 04:05:06 UTC",entries[1].Timestamp);
    Eq("2026-12",entries[0].Month);Eq(true,entries[0].Description.Contains("計算式 A"));
    Eq(true,entries[1].Description.EndsWith("計算式 B"));
    foreach(var item in result.Archive)
    {
        var original=File.ReadAllBytes(Path.Combine(source,item.RelativePath));
        var archived=File.ReadAllBytes(Path.Combine(destination,"LegacyOriginals",item.RelativePath));
        Eq(true,original.SequenceEqual(archived));
        Eq(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)),item.Sha256);
    }
    void RejectIo(Action action){try{action();}catch(IOException){checks++;return;}throw new Exception("Expected IO rejection");}
    RejectIo(()=>WelfareAudit.Desktop.LegacyImport.CreateCandidate(source,destination));
    RejectIo(()=>WelfareAudit.Desktop.LegacyImport.CreateCandidate(source,Path.Combine(source,"new")));
    Eq(true,dec.SequenceEqual(File.ReadAllBytes(Path.Combine(source,"v02-2026-12.dat"))));
    var invalid=Path.Combine(migrationRoot,"invalid");
    File.WriteAllBytes(Path.Combine(source,"v02-2027-02.dat"),new byte[5]);
    Reject(()=>WelfareAudit.Desktop.LegacyImport.CreateCandidate(source,invalid));
    Eq(false,Directory.Exists(invalid));Eq(false,Directory.EnumerateDirectories(migrationRoot,".welfare-import-*").Any());
    Eq("27000",new WelfareAudit.Desktop.Store(destination).Get("2026-12","fGross"));
    imported.Set("2026-12","notice","123456");imported.Save();
    string livePath=Path.Combine(destination,"preview-state.json"),bakPath=livePath+".bak";
    byte[] live=File.ReadAllBytes(livePath),bak=File.ReadAllBytes(bakPath);
    string recovered=Path.Combine(migrationRoot,"recovered");
    WelfareAudit.Desktop.Store.RestoreBackupCandidate(destination,recovered);
    var restored=new WelfareAudit.Desktop.Store(recovered);
    Eq("100000",restored.Get("2026-12","notice"));Eq("27000",restored.Get("2026-12","fGross"));
    Eq(true,live.SequenceEqual(File.ReadAllBytes(livePath)));Eq(true,bak.SequenceEqual(File.ReadAllBytes(bakPath)));
    Eq(true,live.SequenceEqual(File.ReadAllBytes(Path.Combine(recovered,"RecoveryOriginals","previous-current.json"))));
    Eq(true,bak.SequenceEqual(File.ReadAllBytes(Path.Combine(recovered,"RecoveryOriginals","restored-backup.json"))));
    Eq(true,history.SequenceEqual(File.ReadAllBytes(Path.Combine(recovered,"LegacyOriginals","history-2026-12.txt"))));
    Eq(2,restored.State.History.Count(x=>x.Timestamp.StartsWith("旧版 ")));
    RejectIo(()=>WelfareAudit.Desktop.Store.RestoreBackupCandidate(destination,recovered));
    RejectIo(()=>WelfareAudit.Desktop.Store.RestoreBackupCandidate(destination,Path.Combine(destination,"nested")));
    string badSource=Path.Combine(migrationRoot,"badbackup");Directory.CreateDirectory(badSource);
    File.WriteAllText(Path.Combine(badSource,"preview-state.json.bak"),"{");
    string failed=Path.Combine(migrationRoot,"failed-restore");
    try{WelfareAudit.Desktop.Store.RestoreBackupCandidate(badSource,failed);throw new Exception("Expected JSON rejection");}
    catch(System.Text.Json.JsonException){checks++;}
    Eq(false,Directory.Exists(failed));
    Eq(false,Directory.EnumerateDirectories(migrationRoot,".welfare-restore-*").Any());
    Eq("123456",new WelfareAudit.Desktop.Store(destination).Get("2026-12","notice"));
    var copy=Path.Combine(migrationRoot,"new-location");
    imported.CopyToNewFolder(copy);
    var copied=new WelfareAudit.Desktop.Store(copy);
    Eq("123456",copied.Get("2026-12","notice"));
    Eq(true,live.SequenceEqual(File.ReadAllBytes(Path.Combine(copy,"preview-state.json"))));
    Eq(true,bak.SequenceEqual(File.ReadAllBytes(Path.Combine(copy,"preview-state.json.bak"))));
    Eq(true,history.SequenceEqual(File.ReadAllBytes(Path.Combine(copy,"LegacyOriginals","history-2026-12.txt"))));
    RejectIo(()=>imported.CopyToNewFolder(copy));
    RejectIo(()=>imported.CopyToNewFolder(Path.Combine(destination,"nested")));
    var pref=Path.Combine(migrationRoot,"config","location.txt");
    Eq(destination,WelfareAudit.Desktop.Store.ResolveFolder(destination,pref));
    WelfareAudit.Desktop.Store.RememberFolder(pref,copy);
    Eq(copy,WelfareAudit.Desktop.Store.ResolveFolder(destination,pref));
    WelfareAudit.Desktop.Store.RememberFolder(pref,recovered);
    Eq(recovered,WelfareAudit.Desktop.Store.ResolveFolder(destination,pref));
    Eq(copy,File.ReadAllText(pref+".bak"));
    RejectIo(()=>WelfareAudit.Desktop.Store.RememberFolder(pref,Path.Combine(migrationRoot,"missing")));
    Eq(recovered,WelfareAudit.Desktop.Store.ResolveFolder(destination,pref));
    File.WriteAllText(pref,Path.Combine(migrationRoot,"unavailable"));
    Reject(()=>WelfareAudit.Desktop.Store.ResolveFolder(destination,pref));
    Eq(true,live.SequenceEqual(File.ReadAllBytes(livePath)));
    var empty=new WelfareAudit.Desktop.Store(Path.Combine(migrationRoot,"empty"));
    var emptyCopy=Path.Combine(migrationRoot,"empty-copy");
    empty.CopyToNewFolder(emptyCopy);
    Eq(true,File.Exists(Path.Combine(emptyCopy,"preview-state.json")));
    Eq(false,Directory.Exists(empty.Folder));
    // The original backup filename encodes its benefit month, not its report month.
    var monthBackup=Path.Combine(source,"Backup","20261201-v02-2026-12.dat");
    var monthRecovery=Path.Combine(migrationRoot,"month-recovered");
    imported.Set("2026-12","sfGross","99999");
    imported.Set("2026-12","sfInsurance","888");
    imported.Set("2026-11","fGross","28000");
    imported.Set("2026-12","fGross","29000"); // January's report must survive.
    imported.Set("2027-01","notice","654321");
    imported.Save();
    byte[] priorMonthState=File.ReadAllBytes(livePath);
    WelfareAudit.Desktop.LegacyImport.RestoreMonthCandidate(imported,monthBackup,"2026-12",monthRecovery);
    var monthRestored=new WelfareAudit.Desktop.Store(monthRecovery);
    Eq("100000",monthRestored.Get("2026-12","notice"));
    Eq("",monthRestored.Get("2026-12","sfGross"));
    Eq("",monthRestored.Get("2026-12","sfInsurance"));
    Eq("25000",monthRestored.Get("2026-11","fGross"));
    Eq("29000",monthRestored.Get("2026-12","fGross"));
    Eq("654321",monthRestored.Get("2027-01","notice"));
    Eq("31000",monthRestored.SettingForMonth("2027-01","rent"));
    Eq("30000",monthRestored.SettingForMonth("2026-12","rent"));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(livePath)));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(Path.Combine(monthRecovery,"preview-state.json.bak"))));
    Eq(true,dec.SequenceEqual(File.ReadAllBytes(monthBackup)));
    var archivedMonth=Directory.EnumerateFiles(Path.Combine(monthRecovery,"RecoveryOriginals"),Path.GetFileName(monthBackup),SearchOption.AllDirectories).Single();
    Eq(true,dec.SequenceEqual(File.ReadAllBytes(archivedMonth)));
    Eq(true,monthRestored.State.History.Any(x=>x.Description.Contains("旧版月別バックアップ")));
    Eq(2,monthRestored.State.History.Count(x=>x.Timestamp.StartsWith("旧版 ")));
    var wrongMonth=Path.Combine(migrationRoot,"wrong-month");
    Reject(()=>WelfareAudit.Desktop.LegacyImport.RestoreMonthCandidate(imported,monthBackup,"2027-01",wrongMonth));
    Eq(false,Directory.Exists(wrongMonth));
    RejectIo(()=>WelfareAudit.Desktop.LegacyImport.RestoreMonthCandidate(imported,monthBackup,"2026-12",monthRecovery));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(livePath)));

    // Exercise the production Store, not a substitute SQLite prototype.
    string sqlite=Path.Combine(migrationRoot,"sqlite-candidate");
    WelfareAudit.Desktop.Store.CreateDatabaseCandidate(destination,sqlite);
    var sql=new WelfareAudit.Desktop.Store(sqlite);
    Eq(true,sql.UsesDatabase);
    Eq("123456",new WelfareAudit.Desktop.Store(copy).Get("2026-12","notice"));
    Eq(imported.Get("2026-12","notice"),sql.Get("2026-12","notice"));
    Eq(imported.HistoryCount("2026-12"),sql.HistoryCount("2026-12"));
    Eq(true,imported.HistoryPage("2026-12",0,50).Select(x=>x.Description).SequenceEqual(sql.HistoryPage("2026-12",0,50).Select(x=>x.Description)));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(Path.Combine(sqlite,"MigrationOriginals","preview-state.json"))));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(livePath)));
    RejectIo(()=>WelfareAudit.Desktop.Store.CreateDatabaseCandidate(destination,sqlite));
    // Before the first SQLite save, recover the pre-migration JSON backup.
    var originalBackup=livePath+".bak";
    var originalBackupHash=WelfareAudit.Desktop.HistoryDatabase.Hash(originalBackup);
    var originalLiveHash=WelfareAudit.Desktop.HistoryDatabase.Hash(livePath);
    var expectedBackup=System.Text.Json.JsonSerializer.Deserialize<WelfareAudit.Desktop.LocalState>(File.ReadAllText(originalBackup))!;
    string beforeEditRestore=Path.Combine(migrationRoot,"sqlite-before-first-save");
    string uneditedHash=WelfareAudit.Desktop.HistoryDatabase.Hash(sql.PathName);
    WelfareAudit.Desktop.Store.RestoreBackupCandidate(sqlite,beforeEditRestore);
    var restoredUnedited=new WelfareAudit.Desktop.Store(beforeEditRestore);
    Eq(true,restoredUnedited.UsesDatabase);
    Eq(expectedBackup.Months["2026-12"]["notice"],restoredUnedited.Get("2026-12","notice"));
    Eq(expectedBackup.History.Count(x=>x.Month=="2026-12"),restoredUnedited.HistoryCount("2026-12"));
    Eq(originalBackupHash,WelfareAudit.Desktop.HistoryDatabase.Hash(Path.Combine(beforeEditRestore,"MigrationOriginals","preview-state.json.bak")));
    Eq(originalLiveHash,WelfareAudit.Desktop.HistoryDatabase.Hash(Path.Combine(beforeEditRestore,"MigrationOriginals","preview-state.json")));
    Eq(uneditedHash,WelfareAudit.Desktop.HistoryDatabase.Hash(sql.PathName));
    Eq(originalLiveHash,WelfareAudit.Desktop.HistoryDatabase.Hash(livePath));
    Eq(originalBackupHash,WelfareAudit.Desktop.HistoryDatabase.Hash(originalBackup));
    var preEditArchive=Directory.EnumerateFiles(Path.Combine(beforeEditRestore,"RecoveryOriginals"),"previous-current.sqlite3",SearchOption.AllDirectories).Single();
    Eq(sql.Get("2026-12","notice"),WelfareAudit.Desktop.HistoryDatabase.Load(preEditArchive).State.Months["2026-12"]["notice"]);
    var stale=new WelfareAudit.Desktop.Store(sqlite);
    var oldNotice=sql.Get("2026-12","notice");
    int oldCount=sql.HistoryCount("2026-12");
    sql.Set("2026-12","notice","111111","役所通知額");
    sql.State.History.Add(new("2032-03-01 12:00:00","2026-12","変更テスト"));
    sql.Save();
    Eq(0,sql.State.History.Count);
    Eq(oldCount+1,sql.HistoryCount("2026-12"));
    stale.Set("2026-12","notice","222222");
    RejectIo(()=>stale.Save());
    Eq("111111",new WelfareAudit.Desktop.Store(sqlite).Get("2026-12","notice"));
    Eq(oldCount+1,new WelfareAudit.Desktop.Store(sqlite).HistoryCount("2026-12"));
    string sqlitePath=sql.PathName;
    string beforeRestore=WelfareAudit.Desktop.HistoryDatabase.Hash(sqlitePath);
    string restoredSqlite=Path.Combine(migrationRoot,"sqlite-restored");
    WelfareAudit.Desktop.Store.RestoreBackupCandidate(sqlite,restoredSqlite);
    var restoredDb=new WelfareAudit.Desktop.Store(restoredSqlite);
    Eq(oldNotice,restoredDb.Get("2026-12","notice"));
    Eq(oldCount,restoredDb.HistoryCount("2026-12"));
    Eq(beforeRestore,WelfareAudit.Desktop.HistoryDatabase.Hash(sqlitePath));
    var archivedDb=Directory.EnumerateFiles(Path.Combine(restoredSqlite,"RecoveryOriginals"),"previous-current.sqlite3",SearchOption.AllDirectories).Single();
    using(var archivedConnection=WelfareAudit.Desktop.HistoryDatabase.Open(archivedDb))
    using(var cmd=archivedConnection.CreateCommand()){
        cmd.CommandText="SELECT count(*) FROM history WHERE month='2026-12'";
        Eq((long)oldCount+1,Convert.ToInt64(cmd.ExecuteScalar()));
    }
    // Kill a separate process after actual production UPDATE and INSERT, before COMMIT.
    var crashCopy=Path.Combine(migrationRoot,"sqlite-crash");
    sql.CopyToNewFolder(crashCopy);
    var crashPath=Path.Combine(crashCopy,"welfare-state.sqlite3");
    var ready=Path.Combine(migrationRoot,"crash-ready.txt");
    var psi=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
    if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        psi.ArgumentList.Add(typeof(WelfareAudit.Desktop.Store).Assembly.Location);
    psi.ArgumentList.Add("--crash-save-fixture");psi.ArgumentList.Add(crashPath);psi.ArgumentList.Add(ready);
    using(var child=System.Diagnostics.Process.Start(psi)??throw new Exception("Could not start crash fixture"))
    {
        try{
            var timeout=System.Diagnostics.Stopwatch.StartNew();
            while(!File.Exists(ready)&&!child.HasExited&&timeout.ElapsedMilliseconds<30000)
                System.Threading.Thread.Sleep(25);
            Eq(true,File.Exists(ready));
            Eq(true,File.Exists(crashPath+"-journal"));
            Eq(false,child.HasExited);
        }
        finally{if(!child.HasExited)child.Kill();child.WaitForExit();}
    }
    var crashRecovered=new WelfareAudit.Desktop.Store(crashCopy);
    Eq("111111",crashRecovered.Get("2026-12","notice"));
    Eq(oldCount+1,crashRecovered.HistoryCount("2026-12"));
    using(var recoveredConnection=WelfareAudit.Desktop.HistoryDatabase.Open(crashPath))
    using(var check=recoveredConnection.CreateCommand()){
        check.CommandText="PRAGMA integrity_check";Eq("ok",(string)check.ExecuteScalar()!);
    }
    crashRecovered.Set("2026-12","notice","333333");
    crashRecovered.State.History.Add(new("2032-03-01 12:01:00","2026-12","Recovery save"));
    crashRecovered.Save();
    Eq("333333",new WelfareAudit.Desktop.Store(crashCopy).Get("2026-12","notice"));
    Eq(oldCount+2,new WelfareAudit.Desktop.Store(crashCopy).HistoryCount("2026-12"));
    Console.WriteLine("PASS: process killed before production transaction commit; data, history and subsequent save verified");
    string sqliteCopy=Path.Combine(migrationRoot,"sqlite-copy");
    sql.CopyToNewFolder(sqliteCopy);
    var copiedDb=new WelfareAudit.Desktop.Store(sqliteCopy);
    Eq("111111",copiedDb.Get("2026-12","notice"));
    Eq(oldCount+1,copiedDb.HistoryCount("2026-12"));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(Path.Combine(sqliteCopy,"MigrationOriginals","preview-state.json"))));
    Eq(true,priorMonthState.SequenceEqual(File.ReadAllBytes(livePath)));

    // Verify legacy monthly recovery against the actual migrated SQLite store.
    var sqlBeforeMonthRecovery=WelfareAudit.Desktop.HistoryDatabase.Hash(sqlitePath);
    var sqliteMonthRecovery=Path.Combine(migrationRoot,"sqlite-month-recovery");
    WelfareAudit.Desktop.LegacyImport.RestoreMonthCandidate(sql,monthBackup,"2026-12",sqliteMonthRecovery);
    var sqlMonth=new WelfareAudit.Desktop.Store(sqliteMonthRecovery);
    Eq(true,sqlMonth.UsesDatabase);
    Eq("100000",sqlMonth.Get("2026-12","notice"));
    Eq("",sqlMonth.Get("2026-12","sfGross"));
    Eq("",sqlMonth.Get("2026-12","sfInsurance"));
    Eq("25000",sqlMonth.Get("2026-11","fGross"));
    Eq("29000",sqlMonth.Get("2026-12","fGross"));
    Eq("654321",sqlMonth.Get("2027-01","notice"));
    Eq(oldCount+2,sqlMonth.HistoryCount("2026-12"));
    Eq(true,sqlMonth.HistoryPage("2026-12",0,50)[0].Description.Contains("旧版月別バックアップ"));
    Eq(sqlBeforeMonthRecovery,WelfareAudit.Desktop.HistoryDatabase.Hash(sqlitePath));
    Eq(true,dec.SequenceEqual(File.ReadAllBytes(monthBackup)));
    var restoredLegacyFile=Directory.EnumerateFiles(Path.Combine(sqliteMonthRecovery,"RecoveryOriginals"),Path.GetFileName(monthBackup),SearchOption.AllDirectories).Single();
    Eq(true,dec.SequenceEqual(File.ReadAllBytes(restoredLegacyFile)));
    Console.WriteLine("PASS: legacy monthly recovery on migrated SQLite store preserves other months and original files");
}
finally{Directory.Delete(migrationRoot,true);}
Console.WriteLine($"PASS: {checks} synthetic core/legacy checks");
