static class ReportPeriods
{
    private static readonly TimeZoneInfo Turkey = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul");

    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Turkey));

    public static Period Day(DateOnly date) => Period("day", date, date.AddDays(1));

    public static Period[] For(DateOnly date)
    {
        if (date.Year is < 1900 or > 9998) throw new ApiFailure(400, "Rapor tarihi aralık dışında.");
        var monday = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        var month = new DateOnly(date.Year, date.Month, 1);
        return [Period("day", date, date.AddDays(1)), Period("week", monday, monday.AddDays(7)),
            Period("month", month, month.AddMonths(1))];
    }

    public static PeriodSummary Summarize(Period period, IEnumerable<Shift> shifts)
    {
        long work = 0;
        long breaks = 0;
        var open = 0;
        foreach (var shift in shifts)
        {
            var start = shift.StartUtc > period.Start ? shift.StartUtc : period.Start;
            if (shift.EndUtc is null)
            {
                if (start < period.End && start < DateTime.UtcNow) open++;
                continue;
            }
            var end = shift.EndUtc.Value < period.End ? shift.EndUtc.Value : period.End;
            if (end <= start) continue;
            work += (end - start).Ticks;

            var cursor = start;
            foreach (var pause in shift.Breaks.Where(b => b.EndUtc.HasValue).OrderBy(b => b.StartUtc))
            {
                var from = pause.StartUtc > cursor ? pause.StartUtc : cursor;
                var to = pause.EndUtc!.Value < end ? pause.EndUtc.Value : end;
                if (to <= from) continue;
                breaks += (to - from).Ticks;
                cursor = to;
            }
        }
        return new PeriodSummary(period.Kind, period.First, period.Last, Seconds(work), Seconds(breaks),
            Seconds(work - breaks), open);
    }

    private static long Seconds(long ticks) => ticks / TimeSpan.TicksPerSecond;
    private static Period Period(string kind, DateOnly first, DateOnly end) =>
        new(kind, first, end.AddDays(-1), Utc(first), Utc(end));
    private static DateTime Utc(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Turkey);
}
sealed record Period(string Kind, DateOnly First, DateOnly Last, DateTime Start, DateTime End);
sealed record PeriodSummary(string Kind, DateOnly Start, DateOnly End, long GrossSeconds, long BreakSeconds, long NetSeconds, int OpenShifts);
sealed record Shift(long Id, DateTime StartUtc, DateTime? EndUtc, List<Break> Breaks, int ShiftNumber = 0);
sealed record Break(long Id, DateTime StartUtc, DateTime? EndUtc);
sealed record Leave(long Id, string Type, DateOnly StartDate, DateOnly EndDate, decimal Days, bool DeductsAnnual, string Status);
sealed record WorkReport(int EmployeeId, string FullName, IReadOnlyList<PeriodSummary> Periods, IReadOnlyList<Shift> Shifts,
    IReadOnlyList<Leave> Leave, decimal AnnualLeaveBalance);

sealed record PerformanceEmployee(int Id, string FullName, bool Active, int WorkedDays, long WorkSeconds, long NetSeconds, long BreakSeconds, int OpenShifts);
sealed record PerformanceDayEmployee(int Id, string FullName, long WorkSeconds, long NetSeconds, long BreakSeconds);
sealed record PerformanceDay(DateOnly Date, long WorkSeconds, long NetSeconds, long BreakSeconds, int Employees,
    IReadOnlyList<PerformanceDayEmployee> Breakdown);
sealed record PerformanceReport(DateOnly Start, DateOnly End, IReadOnlyList<PerformanceEmployee> Employees, IReadOnlyList<PerformanceDay> Days);
