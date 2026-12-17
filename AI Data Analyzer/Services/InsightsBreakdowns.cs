using System.Text.RegularExpressions;

namespace AI_Data_Analyzer.Services
{
    /// <summary>Results of one numeric column within a group. Sum is empty where a total means nothing.</summary>
    public record GroupValue(string Column, double? Sum, double? Average, bool IsPercent);

    /// <summary>
    /// One category or period. Share and Change are percentages about the main column: its part
    /// of the whole, and the change since the period before. Incomplete marks a first or last
    /// period that the file covers only partly.
    /// </summary>
    public record GroupSummary(string Name, int Rows, List<GroupValue> Values, double? Share, double? Change, bool Incomplete);

    /// <summary>Totals per category or period. Kind is "category", "year", "month" or "day".</summary>
    public record Breakdown(string By, string Kind, string Main, List<GroupSummary> Groups, int NotShown);

    /// <summary>
    /// Picks the most useful totals per category and per period for the written insights.
    /// Everything is calculated here, so the AI never has to do the math.
    /// </summary>
    public static class InsightsBreakdowns
    {
        // Small numbers, because every line adds to the cost of a request.
        private const int MaxCategories = 3;
        private const int MaxDateColumns = 2;
        private const int MaxMeasures = 3;
        private const int MaxGroups = 8;
        private const int MaxPeriods = 24;

        // A month that starts or stops more than this many days from its edge may be incomplete.
        private const int EdgeDays = 5;

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled;

        private static readonly Regex AmountName = new(
            @"total|penjualan|sales|revenue|omzet|omset|pendapatan|nilai|amount|jumlah|subtotal|debit|debet", Options);

        // Adding up prices per unit means nothing, but their average does.
        private static readonly Regex UnitPriceName = new(
            @"harga satuan|unit price|price per|harga per|\brate\b|\btarif\b|kurs", Options);

        public static List<Breakdown> Build(
            List<NumericColumnStats> numeric,
            Dictionary<string, CategoryBreakdown> categories,
            Dictionary<string, Dictionary<string, CategoryBreakdown>> timelines,
            Dictionary<string, (DateTime First, DateTime Last)> dateRanges,
            ICollection<string> yearColumns,
            ICollection<string> skippedColumns)
        {
            var measures = PickMeasures(numeric);
            var result = new List<Breakdown>();

            foreach (var (column, periods) in timelines.Take(MaxDateColumns))
            {
                if (PickPeriod(periods) is not { } period) continue;
                DateTime? first = null, last = null;
                if (period != "Day" && dateRanges.TryGetValue(column, out var range)) (first, last) = range;
                result.Add(ByPeriod(column, period.ToLowerInvariant(), periods[period], measures, first, last));
            }

            foreach (var column in yearColumns)
                if (categories.TryGetValue(column, out var years) && years.Names.Count <= MaxPeriods)
                    result.Add(ByPeriod(column, "year", InOrder(years), measures, null, null));

            // Columns with few different values make the clearest comparisons.
            foreach (var (column, data) in categories
                .Where(c => !yearColumns.Contains(c.Key) && !skippedColumns.Contains(c.Key))
                .OrderBy(c => c.Value.Names.Count).Take(MaxCategories))
                result.Add(ByCategory(column, data, measures));

            return result;
        }

        // The main column comes first: one named like an amount, or else the first that can be added up.
        private static List<NumericColumnStats> PickMeasures(List<NumericColumnStats> numeric)
        {
            var main = numeric.FirstOrDefault(s => CanAddUp(s) && AmountName.IsMatch(s.Column))
                ?? numeric.FirstOrDefault(CanAddUp)
                ?? numeric.FirstOrDefault();
            return main == null ? [] : numeric.Where(s => s != main).Prepend(main).Take(MaxMeasures).ToList();
        }

        private static bool CanAddUp(NumericColumnStats s) => !s.IsPercent && !UnitPriceName.IsMatch(s.Column);

        // Months when possible, years for long files, days when everything falls in one month.
        private static string? PickPeriod(Dictionary<string, CategoryBreakdown> periods)
        {
            int Count(string p) => periods.TryGetValue(p, out var data) ? data.Names.Count : 0;
            if (Count("Month") is >= 2 and <= MaxPeriods) return "Month";
            if (Count("Year") is >= 2 and <= MaxPeriods) return "Year";
            return Count("Day") is >= 2 and <= 31 ? "Day" : null;
        }

        private static Breakdown ByPeriod(string column, string kind, CategoryBreakdown data,
            List<NumericColumnStats> measures, DateTime? first, DateTime? last)
        {
            int count = data.Names.Count;
            bool startsLate = first is { } f && (kind == "year" ? f.DayOfYear : f.Day) > EdgeDays;
            bool stopsEarly = last is { } l && (kind == "year"
                ? (new DateTime(l.Year, 12, 31) - l.Date).Days
                : DateTime.DaysInMonth(l.Year, l.Month) - l.Day) >= EdgeDays;
            bool Incomplete(int i) => (i == 0 && startsLate) || (i == count - 1 && stopsEarly);

            var groups = Enumerable.Range(0, count).Select(i =>
            {
                var values = Values(data, i, measures);
                // Comparing with half a month would show a drop that isn't there.
                double? change = null;
                if (i > 0 && !Incomplete(i) && !Incomplete(i - 1)
                    && values.FirstOrDefault()?.Sum is { } now
                    && Values(data, i - 1, measures).FirstOrDefault()?.Sum is { } before && before > 0)
                    change = (now - before) / before * 100;
                return new GroupSummary(data.Names[i], data.Rows[i], values, null, change, Incomplete(i));
            }).ToList();
            return new(column, kind, measures.FirstOrDefault()?.Column ?? "", groups, 0);
        }

        private static Breakdown ByCategory(string column, CategoryBreakdown data, List<NumericColumnStats> measures)
        {
            var main = measures.FirstOrDefault();
            bool adds = main != null && CanAddUp(main);
            var sums = adds ? data.Sums[main!.Column] : [];
            double whole = sums.Sum(s => s ?? 0);
            // A share of the whole only makes sense when nothing is negative.
            bool hasShare = adds && whole > 0 && double.IsFinite(whole) && sums.All(s => s is null or >= 0);

            var groups = Enumerable.Range(0, data.Names.Count).Select(i =>
            {
                var values = Values(data, i, measures);
                double? share = hasShare && values[0].Sum is { } sum ? sum / whole * 100 : null;
                return new GroupSummary(data.Names[i], data.Rows[i], values, share, null, false);
            })
            .OrderByDescending(g => adds ? g.Values[0].Sum ?? double.NegativeInfinity : g.Rows)
            .ToList();
            return new(column, "category", main?.Column ?? "", groups.Take(MaxGroups).ToList(),
                Math.Max(0, groups.Count - MaxGroups));
        }

        private static List<GroupValue> Values(CategoryBreakdown data, int group, List<NumericColumnStats> measures) =>
            measures.Select(m =>
            {
                int count = data.ValueCounts[m.Column][group];
                double? sum = count > 0 ? data.Sums[m.Column][group] : null;
                return new GroupValue(m.Column, CanAddUp(m) ? sum : null, sum / count, m.IsPercent);
            }).ToList();

        private static CategoryBreakdown InOrder(CategoryBreakdown data)
        {
            var order = Enumerable.Range(0, data.Names.Count)
                .OrderBy(i => int.TryParse(data.Names[i], out int year) ? year : int.MaxValue).ToList();
            return new(order.Select(i => data.Names[i]).ToList(), order.Select(i => data.Rows[i]).ToList(),
                data.Sums.ToDictionary(s => s.Key, s => order.Select(i => s.Value[i]).ToList()),
                data.ValueCounts.ToDictionary(c => c.Key, c => order.Select(i => c.Value[i]).ToList()));
        }
    }
}
