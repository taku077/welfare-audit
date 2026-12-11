using System.Globalization;
using System.Security.Cryptography;
namespace WelfareAudit.Core;

// Read-only migration staging. Never activate a partially mapped historical record.
// Raw values and original bytes are retained; unmapped fields are explicit.
public sealed record LegacyStagedMonth(string BenefitMonth,string ReportMonth,string Version,
    string Sha256,byte[] Original,Dictionary<string,string> RawFields,
    Dictionary<string,string> RawSettings,Dictionary<string,string> AuditInputs,
    Dictionary<string,string> ReportInputs,Dictionary<string,string> UnmappedFields);
public static class LegacyMigration
{
    private static readonly Dictionary<string,string> AuditMap=new()
    {
        ["FB"]="sfBasic",["FR"]="sfRecognized",["AB"]="saBasic",["AR"]="saRecognized",
        ["AO"]="saExpense",["TERM"]="sTerm",["EXTRA"]="sExtra",["OTHER"]="sOther",
        ["ADJ"]="sAdjOverride",["PREV"]="sPrevEstimate",
        ["GM"]="oMin",["GF"]="ofGross",["GT"]="ofTransit",["GB"]="ofBasic",
        ["GR"]="ofRecognized",["GFI"]="ofInsurance",["GA"]="oaGross",["GAT"]="oaTransit",
        ["GI"]="oaInsurance",["GO"]="oaExpense",["GAB"]="oaBasic",["GAR"]="oaRecognized",
        ["GADJ"]="oAdj",["GP"]="notice",["GTERM"]="oTerm",["GEXTRA"]="oExtra",
        ["GOTHER"]="oOther",["GPREV"]="oPrevEstimate",["GPM"]="oPrevMin",
        ["GBEFORE"]="oPrevBefore",["GPOSTPAY"]="oPostRecorded",["PAYDATE"]="noticeDate"
    };
    private static readonly Dictionary<string,string> ReportMap=new()
    {
        ["FD"]="fDate",["FG"]="fGross",["FT"]="fTransit",["FCHECK"]="fDone",
        ["FMEMO"]="fMemo",["FPLAN"]="fPlan",["FWORKER"]="fWorker",["FTRIPS"]="fTrips",
        ["AD"]="aDate",["AG"]="aGross",["AT"]="aTransit",["AI"]="aInsurance",
        ["ACHECK"]="aDone",["AMEMO"]="aMemo",["APLAN"]="aPlan",["AWORKER"]="aWorker",["ATRIPS"]="aTrips"
    };
    public static LegacyStagedMonth Stage(string fileName,ReadOnlySpan<byte> bytes)
    {
        var record=LegacyReader.Decode(bytes);
        string name=Path.GetFileName(fileName);
        bool oldest=record.Version=="WLT01";
        string prefix=oldest?"":"v02-";
        if(!name.StartsWith(prefix,StringComparison.Ordinal)||!name.EndsWith(".dat",StringComparison.Ordinal)||
            name.Length!=prefix.Length+11||
            !DateOnly.TryParseExact(name.Substring(prefix.Length,7)+"-01","yyyy-MM-dd",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var benefit)||benefit.Year<1901||benefit.Year>2199)
            throw new InvalidDataException("Record filename does not identify a supported benefit month");
        string Month(DateOnly d)=>d.ToString("yyyy-MM",CultureInfo.InvariantCulture);
        var raw=LegacyReader.FieldNames.Select((k,i)=>(k,v:record.Fields[i])).ToDictionary(x=>x.k,x=>x.v);
        var settings=record.Settings.Select((v,i)=>(k:LegacyReader.SettingNames[i],v)).ToDictionary(x=>x.k,x=>x.v);
        Dictionary<string,string> Map(Dictionary<string,string> map)=>map.ToDictionary(x=>x.Value,x=>raw[x.Key]);
        var unmapped=raw.Where(x=>!AuditMap.ContainsKey(x.Key)&&!ReportMap.ContainsKey(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
        return new(Month(benefit),Month(benefit.AddMonths(-1)),record.Version,
            Convert.ToHexString(SHA256.HashData(bytes)),bytes.ToArray(),raw,settings,Map(AuditMap),Map(ReportMap),unmapped);
    }
}
