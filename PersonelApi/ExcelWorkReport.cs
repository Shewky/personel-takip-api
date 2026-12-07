using System.Globalization;

sealed record ExcelColumn(string Label, Period? Range, decimal Target, bool Selected);
sealed record ExcelPlan(string Name, ExcelColumn[] Columns);
sealed record ExcelEmployee(string Name, Dictionary<long, Shift> Shifts);

static class ExcelWorkReport
{

    public static ExcelPlan Plan(string mode, DateOnly date, WorkTargets settings)
    {
        if (date.Year is < 1900 or > 9998 || mode is not ("day" or "week" or "month"))
            throw new ApiFailure(400, "Rapor türünü ve tarihini kontrol edin.");
        var daily = settings.Daily ?? 9m;
        var weekly = settings.Weekly ?? 45m;
        var monthly = settings.Monthly ?? Math.Round(weekly * 52 / 12, 2);
        if (mode == "day")
        {
            var first = new DateOnly(date.Year, date.Month, 1);
            var count = first.AddMonths(1).DayNumber - first.DayNumber;
            return new($"Gunluk-Mesai-{first:yyyy-MM}.xls", Enumerable.Range(1,31)
                .Select(day => new ExcelColumn(day.ToString(CultureInfo.InvariantCulture),
                    day <= count ? ReportPeriods.Day(first.AddDays(day-1)) : null, daily, day == date.Day)).ToArray());
        }
        if (mode == "week")
        {
            var monday = date.AddDays(-(((int)date.DayOfWeek+6)%7));
            var thursday = monday.AddDays(3);
            var origin = new DateOnly(thursday.Year, thursday.Month, 1);
            var rows = new List<ExcelColumn>();
            for (var day = origin; day.Month == origin.Month; day = day.AddDays(1))
            {
                if (day.DayOfWeek != DayOfWeek.Thursday) continue;
                var start = day.AddDays(-3);
                rows.Add(new((rows.Count+1).ToString(CultureInfo.InvariantCulture),
                    Range("week", start, start.AddDays(7)), weekly, start == monday));
            }
            return new($"Haftalik-Mesai-{origin:yyyy-MM}.xls", rows.ToArray());
        }
        return new($"Aylik-Mesai-{date:yyyy}.xls", Enumerable.Range(1,12).Select(month =>
        {
            var first = new DateOnly(date.Year, month, 1);
            return new ExcelColumn(month.ToString(CultureInfo.InvariantCulture),
                Range("month",first,first.AddMonths(1)),monthly,month==date.Month);
        }).ToArray());
    }

    private static Period Range(string kind, DateOnly start, DateOnly until) =>
        new(kind, start, until.AddDays(-1), ReportPeriods.Day(start).Start, ReportPeriods.Day(until).Start);

    public static byte[] Write(ExcelPlan plan, IReadOnlyList<ExcelEmployee> people)
    {
        var rows = new List<object[]> {
            new[] {"Personel adı"}.Concat(plan.Columns.Select(c=>c.Label)).Append("Toplam saat").ToArray()
        };
        var today = ReportPeriods.Today;
        foreach (var item in people)
        {
            var hours = plan.Columns.Select(c=>c.Range is null || c.Range.First>today
                ? (decimal?)null : Math.Round(ReportPeriods.Summarize(c.Range,item.Shifts.Values).GrossSeconds/3600m,2)).ToArray();
            rows.Add(new[] {item.Name}.Concat(plan.Columns.Select((c,i)=>hours[i] is decimal actual ? Delta(actual-c.Target) : ""))
                .Append("").ToArray());
            rows.Add(new[] {"Toplam saat"}.Concat(hours.Select(DisplayHours))
                .Append(DisplayHours(hours.Sum())).ToArray());
        }
        return BinaryExcel.Write(rows, Array.FindIndex(plan.Columns, c=>c.Selected)+1);
    }
    private static object DisplayHours(decimal? hours) => hours is decimal value && value != 0 ? value : "";

    private static string Delta(decimal value) => value == 0 ? "✓"
        : (value > 0 ? "+" : "") + value.ToString("0.##",CultureInfo.InvariantCulture);

}
