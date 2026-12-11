using System.Globalization;
namespace WelfareAudit.Core;

// Port of the arithmetic and month relationships from the legacy model.
// Rate-table validity and administrative edge cases require separate review.
public static class Audit
{
    public sealed record Months(DateOnly Benefit, DateOnly Report, DateOnly ForecastWork,
        DateOnly ForecastPay, DateOnly ActualWork, DateOnly ActualPay, DateOnly ActualRecognition,
        DateOnly ForecastSettlement);
    public static Months ReportMonths(DateOnly benefit)
    {
        var b = new DateOnly(benefit.Year, benefit.Month, 1);
        static DateOnly End(DateOnly d) => d.AddMonths(1).AddDays(-1);
        return new(b,b.AddMonths(-1),b.AddMonths(-2),End(b.AddMonths(-1)),
            b.AddMonths(-3),End(b.AddMonths(-2)),b.AddMonths(-1),b.AddMonths(1));
    }
    public static long? ParseYen(string? text, bool signed = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().Replace("，", ",").Replace("−", "-");
        for (var i = 0; i < 10; i++) s = s.Replace((char)('０'+i),(char)('0'+i));
        // Accept plain digits and properly grouped thousands, not decimals or arbitrary punctuation.
        if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^[+-]?(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)$"))
            throw new FormatException("Invalid yen amount");
        if (!long.TryParse(s.Replace(",",""),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n)
            || (!signed && n < 0) || n < -1000000000L || n > 1000000000L)
            throw new FormatException("Yen amount out of range");
        return n;
    }
    public static long BasicDeductionLegacy(long gross)
    {
        if (gross < 0) throw new ArgumentOutOfRangeException(nameof(gross));
        if (gross <= 15199) return gross;
        if (gross < 19000) return 15200;
        return checked(15600 + (gross-19000)/4000*400);
    }
    // Verified limited profile: ordinary single-person home household, age 20–64,
    // grade 3-1, winter district VI. Not a nationwide or historical rate engine.
    // MHLW October 2026 calculation guide: https://www.mhlw.go.jp/content/001152601.pdf
    // Public assistance standards, Schedule 1: https://www.mhlw.go.jp/web/t_doc?dataId=82051000&dataType=0
    // October 2026 special measure is for one year: https://www.mhlw.go.jp/stf/newpage_76324.html
    public sealed record VerifiedMinimum(long First,long Second,long Special,long Transitional,long Winter,long Rent,long Term)
    {
        public long Minimum => checked(First+Second+Special+Transitional+Winter+Rent);
    }
    public static VerifiedMinimum? SingleAdultGrade31VI(DateOnly month,long? count,long? age,long? rent)
    {
        if(month<new DateOnly(2026,10,1)||month>=new DateOnly(2027,10,1)||count!=1||age is null||age<20||age>64||rent is null||rent<0)
            return null;
        return new(41290,27790,2500,0,month.Month is >=11 or <=3?2630:0,rent.Value,month.Month==12?11890:0);
    }
    public sealed record Income(long? Gross,long? Transit = null,long? BasicOverride = null,
        long? Insurance = null,long? OtherExpense = null,long? RecognitionOverride = null);
    public sealed record Recognition(long? Basic,long? Amount);
    public static Recognition Recognize(Income input,bool actual)
    {
        var basic = input.BasicOverride ?? (input.Gross is long g ? BasicDeductionLegacy(g) : null);
        if (input.RecognitionOverride is long r) return new(basic,r);
        if (input.Gross is not long gross || basic is not long deduction) return new(basic,null);
        return new(basic,Math.Max(0, checked(gross-(input.Transit??0)-deduction
            -(input.Insurance??0)-(actual?(input.OtherExpense??0):0))));
    }
    public sealed record Settlement(long Before,long After,long Adjustment);
    public static Settlement? Reconcile(long? previousMinimum,long? previousEstimate,
        long? previousActual,long? previousOther = null)
    {
        if (previousMinimum is not long m || previousEstimate is not long e || previousActual is not long a) return null;
        var before = Math.Max(0,checked(m-e-(previousOther??0)));
        var after = Math.Max(0,checked(m-a-(previousOther??0)));
        return new(before,after,checked(after-before));
    }
    public sealed record Payment(long BeforeSettlement,long AfterSettlement,long Total,
        long TermAid,long ExtraAid);
    public static Payment? Calculate(long? minimum,long? estimate,long? adjustment = null,
        long? otherIncome = null,long? termAid = null,long? extraAid = null)
    {
        if (minimum is not long m || estimate is not long e) return null;
        // Preserve legacy intermediate signed amounts and final zero floor.
        var before = checked(m-e-(otherIncome??0));
        var after = checked(before+(adjustment??0));
        return new(before,after,Math.Max(0,checked(after+(termAid??0)+(extraAid??0))),termAid??0,extraAid??0);
    }
    public static long? Difference(long? self,long? official) =>
        self is long s && official is long o ? checked(s-o) : null;
}
