using System.Globalization;
using System.IO.Compression;
using System.Xml;

sealed record ExcelColumn(string Label, Period? Range, decimal Target, bool Selected);
sealed record ExcelPlan(string Name, ExcelColumn[] Columns);
sealed record ExcelEmployee(string Name, Dictionary<long, Shift> Shifts);

static class ExcelWorkReport
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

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
            return new($"Gunluk-Mesai-{first:yyyy-MM}.xlsx", Enumerable.Range(1,31)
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
            return new($"Haftalik-Mesai-{origin:yyyy-MM}.xlsx", rows.ToArray());
        }
        return new($"Aylik-Mesai-{date:yyyy}.xlsx", Enumerable.Range(1,12).Select(month =>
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
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            Part(archive,"[Content_Types].xml","""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Default Extension="xml" ContentType="application/xml"/>
                <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Part(archive,"_rels/.rels","""
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Part(archive,"xl/workbook.xml","""
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                <sheets><sheet name="Mesai" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Part(archive,"xl/_rels/workbook.xml.rels","""
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            Part(archive,"xl/styles.xml","""
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
                  <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFD7ECE4"/><bgColor indexed="64"/></patternFill></fill></fills>
                  <borders count="1"><border/></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """);
            using var stream = archive.CreateEntry("xl/worksheets/sheet1.xml").Open();
            using var xml = XmlWriter.Create(stream,new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) });
            xml.WriteStartElement("worksheet",Spreadsheet);
            xml.WriteStartElement("cols",Spreadsheet);
            xml.WriteStartElement("col",Spreadsheet);
            xml.WriteAttributeString("min","1");xml.WriteAttributeString("max","1");
            xml.WriteAttributeString("width","34");xml.WriteAttributeString("customWidth","1");
            xml.WriteEndElement();xml.WriteEndElement();
            xml.WriteStartElement("sheetData",Spreadsheet);
            Row(xml, new[] {"Personel adı"}.Concat(plan.Columns.Select(c=>c.Label)).Append("Toplam saat").ToArray(), Array.FindIndex(plan.Columns, c=>c.Selected)+1);
            var today = ReportPeriods.Today;
            foreach (var item in people)
            {
                var hours = plan.Columns.Select(c=>c.Range is null || c.Range.First>today
                    ? (decimal?)null : Math.Round(ReportPeriods.Summarize(c.Range,item.Shifts.Values).NetSeconds/3600m,2)).ToArray();
                var differences=plan.Columns.Select((c,i)=>hours[i] is decimal actual ? Delta(actual-c.Target) : "").ToArray();
                Row(xml,new[] {item.Name}.Concat(differences).Append("").ToArray());
                Row(xml,new[] {"Toplam saat"}.Concat(hours.Select(x=>x.HasValue?(object)x.Value:""))
                    .Append(Math.Round(hours.Sum()??0,2)).ToArray());
            }
            xml.WriteEndElement();xml.WriteEndElement();
        }
        return output.ToArray();
    }

    private static string Delta(decimal value) => value == 0 ? "✓"
        : (value > 0 ? "+" : "") + value.ToString("0.##",CultureInfo.InvariantCulture);

    private static void Part(ZipArchive archive,string name,string data)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(),new System.Text.UTF8Encoding(false));
        writer.Write(data);
    }

    private static void Row(XmlWriter xml, IEnumerable<object> cells, int selectedColumn = -1)
    {
        xml.WriteStartElement("row",Spreadsheet);
        var column = 0;
        foreach (var cell in cells)
        {
            xml.WriteStartElement("c",Spreadsheet);
            if (selectedColumn >= 0) xml.WriteAttributeString("s", column == selectedColumn ? "2" : "1");
            column++;
            if (cell is decimal number)
                xml.WriteElementString("v",Spreadsheet,number.ToString("0.##",CultureInfo.InvariantCulture));
            else
            {
                xml.WriteAttributeString("t","inlineStr");
                xml.WriteStartElement("is",Spreadsheet);
                var text = new string(cell.ToString()!.Where(character=>!char.IsControl(character) || character is '\n' or '\r' or '\t').ToArray());
                xml.WriteElementString("t",Spreadsheet,text);
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }
}
