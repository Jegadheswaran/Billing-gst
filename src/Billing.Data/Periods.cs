using Billing.Core;

namespace Billing.Data;

public enum PeriodKind { Today, Week, Month, Days30, Days90, Year, Custom }

/// <summary>A period and the earlier period it is fairly compared with.</summary>
public sealed record Span(PeriodKind Kind, DateOnly From, DateOnly To, DateOnly PreviousFrom, DateOnly PreviousTo)
{
    public int Days => To.DayNumber - From.DayNumber + 1;

    /// <summary>The period ends today, except a custom one. Month and year to date are compared with the same days a month or a year before.</summary>
    public static Span For(PeriodKind kind, DateOnly today, DateOnly? from = null, DateOnly? to = null)
    {
        switch (kind)
        {
            case PeriodKind.Today: return Before(kind, today, today);
            case PeriodKind.Week:
                var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                return new(kind, monday, today, monday.AddDays(-7), today.AddDays(-7));
            case PeriodKind.Month:
                var first = new DateOnly(today.Year, today.Month, 1);
                return new(kind, first, today, first.AddMonths(-1), today.AddMonths(-1));
            case PeriodKind.Days30: return Before(kind, today.AddDays(-29), today);
            case PeriodKind.Days90: return Before(kind, today.AddDays(-89), today);
            case PeriodKind.Year:
                var start = FinancialYear.Of(today).Start;
                return new(kind, start, today, start.AddYears(-1), today.AddYears(-1));
            default:
                var (a, b) = (from ?? throw new BillingException("Enter the first date of the period."), to ?? throw new BillingException("Enter the last date of the period."));
                if (b < a) throw new BillingException("The last date cannot be before the first date.");
                if (b.DayNumber - a.DayNumber > 3660) throw new BillingException("Choose a period of ten years or less.");
                return Before(kind, a, b);
        }
    }

    /// <summary>The same number of days just before.</summary>
    private static Span Before(PeriodKind kind, DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        return new(kind, from, to, from.AddDays(-days), from.AddDays(-1));
    }

    /// <summary>A period shorter than a week is drawn with the days before it, so the chart has something to compare with.</summary>
    public DateOnly ChartFrom => Days < 7 ? To.AddDays(-6) : From;
}

public sealed record DayFigures(DateOnly Day, decimal Billed, decimal Received, long Issued);

/// <param name="InPeriod">False for the days drawn only for comparison.</param>
public sealed record TrendBucket(DateOnly From, DateOnly To, decimal Billed, decimal Received, long Issued, bool InPeriod);

/// <param name="Billed">The total of issued invoices, GST included.</param>
public sealed record PeriodTotals(decimal Billed, decimal Taxable, decimal Gst, long Issued, decimal Received);

/// <summary>Everything the dashboard shows for one period. Drafts and cancelled invoices never count.</summary>
/// <param name="Before">Null when the records do not reach back to the start of the earlier period, so there is nothing fair to compare with.</param>
/// <param name="Paid">The period's invoices that are fully paid by now.</param>
/// <param name="Settled">What has been paid so far towards the period's invoices, whenever it was received.</param>
public sealed record PeriodFigures(
    Span Span, PeriodTotals Now, PeriodTotals? Before, long Paid, long Pending, decimal PendingAmount, long Overdue, decimal OverdueAmount, decimal Settled,
    IReadOnlyList<DayFigures> Days, IReadOnlyList<Share> Work, IReadOnlyList<Share> Customers)
{
    /// <summary>Daily up to 31 days, weekly up to 120, monthly beyond.</summary>
    public IReadOnlyList<TrendBucket> Trend()
    {
        var count = Days.Count;
        List<List<DayFigures>> groups = count <= 31 ? [.. Days.Select(x => new List<DayFigures> { x })]
            : count <= 120 ? [.. Days.Chunk(7).Select(x => x.ToList())]
            : [.. Days.GroupBy(x => (x.Day.Year, x.Day.Month)).Select(x => x.ToList())];
        return [.. groups.Select(x => new TrendBucket(x[0].Day, x[^1].Day, x.Sum(d => d.Billed), x.Sum(d => d.Received), x.Sum(d => d.Issued), x[^1].Day >= Span.From))];
    }
}

/// <summary>What needs attention today.</summary>
public sealed record Attention(long Overdue, decimal OverdueAmount, long DueSoon, decimal DueSoonAmount, long Drafts)
{
    public int Count => (Overdue > 0 ? 1 : 0) + (DueSoon > 0 ? 1 : 0) + (Drafts > 0 ? 1 : 0);
}
