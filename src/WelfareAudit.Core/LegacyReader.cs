using System.Text;
namespace WelfareAudit.Core;

// Read-only decoder: Win32 wchar_t records use 2-byte UTF-16LE cells.
// No original files are modified. Unknown or malformed layouts fail closed.
public sealed record LegacyMonth(string Version,string[] Settings,string[] Fields);
public static class LegacyReader
{
    public const int CellChars = 80, SettingsCount = 12, CurrentFields = 65;
    public static readonly string[] FieldNames = (
        "FD FG FT FB FR AD AG AT AI AO AB AR MIN WIN TERM EXTRA OTHER ADJ PREV GM GF GT GB GR GA GAT GI GO GAB GAR GADJ GP GTERM GEXTRA GOTHER FIRST SECOND SPECIAL ACHECK FCHECK RCHECK AMEMO FMEMO RD RG RMEMO PAYDATE GPREV GFIRST GSECOND GWIN GSPECIAL GRENT GPM GBEFORE GAFTER GBASEPAY GPOSTPAY GFI APLAN FPLAN AWORKER FWORKER ATRIPS FTRIPS").Split(' ');
    public static readonly string[] SettingNames = "CITY GRADE ZONE COUNT AGE1 AGE2 AGE3 AGE4 AGE5 RENT SDAY EXADD".Split(' ');
    private static string Cell(ReadOnlySpan<byte> bytes)
    {
        var s = Encoding.Unicode.GetString(bytes);
        var end = s.IndexOf('\0');
        if (end < 0) throw new InvalidDataException("Unterminated UTF-16 field");
        return s[..end];
    }
    public static LegacyMonth Decode(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length>=16 && Cell(bytes[..16])=="WLT01")
        {
            if(bytes.Length!=16+11*40*2)throw new InvalidDataException("Unexpected WLT01 record length");
            var oldFields=new string[CurrentFields];
            Array.Fill(oldFields,string.Empty);
            string[] map={"MIN","FR","OTHER","TERM","EXTRA","FD","PREV","AR","AD","ADJ","GP"};
            for(int i=0;i<map.Length;i++)
                oldFields[Array.IndexOf(FieldNames,map[i])]=Cell(bytes.Slice(16+i*80,80));
            // WLT01 has no embedded settings. Never fabricate historical settings.
            return new("WLT01",Array.Empty<string>(),oldFields);
        }
        if (bytes.Length < 32) throw new InvalidDataException("Record too short");
        string magic = Cell(bytes[..16]);
        int count = magic switch { "WAV17"=>65,"WAV16"=>59,"WAV09"=>53,"WAV05"=>46,"WAV02"=>38,
            _=>throw new InvalidDataException("Unsupported record version") };
        if (bytes.Length != 32+(SettingsCount+count)*CellChars*2)
            throw new InvalidDataException("Unexpected record length");
        if (Cell(bytes.Slice(16,16))!="WAS02") throw new InvalidDataException("Invalid settings marker");
        var settings = new string[SettingsCount];
        var fields = new string[CurrentFields];
        Array.Fill(fields,string.Empty);
        for(int i=0;i<SettingsCount;i++) settings[i]=Cell(bytes.Slice(32+i*160,160));
        for(int i=0;i<count;i++) fields[i]=Cell(bytes.Slice(32+(SettingsCount+i)*160,160));
        return new(magic,settings,fields);
    }
}
