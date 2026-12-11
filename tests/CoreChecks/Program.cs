using System.Text;
using WelfareAudit.Core;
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
Console.WriteLine($"PASS: {checks} synthetic core/legacy checks");
