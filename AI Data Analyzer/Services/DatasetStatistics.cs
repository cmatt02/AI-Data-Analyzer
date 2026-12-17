using System.Globalization;
using System.Text.RegularExpressions;

namespace AI_Data_Analyzer.Services
{
    public record NumericColumnStats(
        string Column, int Count, double? Mean, double? Median, double? Min, double? Max,
        double? StdDev, int? Outliers, double? Sum, bool IsPercent = false,
        double? LowestOutlier = null, double? HighestOutlier = null);

    public record ValueCount(string Value, int Count);

    public record TextColumnStats(string Column, int Count, int Unique, List<ValueCount> MostCommon);

    /// <summary>
    /// Bar i covers Edges[i] up to, but not including, Edges[i + 1]. When there is one edge
    /// per bar, each bar stands for that single value.
    /// </summary>
    public record Histogram(List<double> Edges, List<int> Counts);

    /// <summary>Rows per category, plus the sum and value count of each numeric column.</summary>
    public record CategoryBreakdown(
        List<string> Names, List<int> Rows,
        Dictionary<string, List<double?>> Sums, Dictionary<string, List<int>> ValueCounts);

    /// <summary>First and last are written out for display. Days is 0 when only months are known.</summary>
    public record DateColumnStats(string Column, int Count, string First, string Last, int Days);

    /// <summary>Statistics and chart summaries, always calculated from every row.</summary>
    public static class DatasetStatistics
    {
        public const string BlankCategory = "(blank)";
        private const int MaxCategories = 200;

        private static readonly Regex IdName = new(
            @"^(no|nr|nomor|id|index|#)\.?$|[_\s-]id$|^id[_\s-]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CodeName = new(
            @"^(coa|acc(oun)?t\.?\s*(no|code|number)?|code|kode|nik|npwp|nip|nim|zip)\.?$|^(kode|no\.?|nomor)[_\s-]*(akun|coa|rek|pos|telp|hp|barang|customer|pelanggan|supplier)|[_\s-](code|kode|coa)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex YearName = new(
            @"(^|[\s_-])(tahun|thn|year|yr|periode?)([\s_-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneName = new(
            @"(^|[\s_.-])(phone|telp|telepon|telephone|tlp|hp|handphone|ponsel|whatsapp|wa|mobile|fax)([\s_.-]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 0812..., 00123 or +62812...: real amounts are never written like this.
        private static readonly Regex LabelDigits = new(@"^(0\d+|\+\d{9,})$", RegexOptions.Compiled);

        /// <summary>
        /// True for years, such as 2024 in a column called "Tahun". They are useful for
        /// grouping, but their total means nothing.
        /// </summary>
        public static bool LooksLikeYear(string column, List<double?> values) =>
            YearName.IsMatch(column.Trim())
            && values.All(v => v is null || (v == Math.Floor(v.Value) && v is >= 1900 and <= 2100));

        private static readonly Regex PrivateName = new(
            @"(^|[\s_.-])(e-?mail|surel|nik|ktp|npwp|passport|paspor|rekening|no\.?[\s_-]*rek|bpjs)([\s_.-]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// True when a column is named like a phone number, email address or ID number. The
        /// values of such columns are never sent to the AI.
        /// </summary>
        public static bool HasPrivateName(string column) =>
            PhoneName.IsMatch(column.Trim()) || PrivateName.IsMatch(column.Trim());

        /// <summary>True for phone numbers and codes written with leading zeros.</summary>
        public static bool LooksLikePhoneOrCode(string column, IEnumerable<string> textValues, List<double?> values) =>
            textValues.Any(v => LabelDigits.IsMatch(v))
            // Excel drops the leading zero, so there the column name and the length decide.
            || (PhoneName.IsMatch(column.Trim())
                && values.All(v => v is null || (v == Math.Floor(v.Value) && v >= 1e8)));

        /// <summary>
        /// True for numbers used as labels, such as account codes. Adding them up means
        /// nothing, but grouping by them does.
        /// </summary>
        public static bool LooksLikeCode(string column, IEnumerable<double?> values) =>
            CodeName.IsMatch(column.Trim()) && values.All(v => v is null || v == Math.Floor(v.Value));

        /// <summary>
        /// True for row numbers and IDs, where an average or a total has no meaning:
        /// unique whole numbers that are named like an ID or simply count up from 0 or 1.
        /// </summary>
        public static bool LooksLikeId(string column, List<double?> values)
        {
            var present = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (present.Count < 3 || present.Any(v => v != Math.Floor(v))) return false;
            if (present.Distinct().Count() != present.Count) return false;

            if (IdName.IsMatch(column.Trim())) return true;

            return present[0] is 0 or 1
                && present.Zip(present.Skip(1), (a, b) => b - a).All(step => step == 1);
        }

        public static NumericColumnStats Describe(string column, List<double?> values, bool isPercent = false)
        {
            var sorted = Sorted(values);
            int n = sorted.Count;
            if (n == 0) return new(column, 0, null, null, null, null, null, null, null, isPercent);

            double mean = sorted.Average();

            // Sample standard deviation, the same as Excel's STDEV.S.
            double? stdDev = n > 1
                ? Finite(Math.Sqrt(sorted.Sum(v => (v - mean) * (v - mean)) / (n - 1)))
                : null;

            // Outliers: more than 1.5 x the interquartile range outside the middle half.
            // With fewer than 4 values the quartiles say nothing useful.
            int? outliers = null;
            double? lowestOutlier = null, highestOutlier = null;
            if (n >= 4)
            {
                double q1 = Quantile(sorted, 0.25), q3 = Quantile(sorted, 0.75);
                double reach = 1.5 * (q3 - q1);
                var outside = sorted.Where(v => v < q1 - reach || v > q3 + reach).ToList();
                outliers = outside.Count;
                if (outside.Count > 0) (lowestOutlier, highestOutlier) = (outside[0], outside[^1]);
            }

            return new(column, n, Finite(mean), Finite(Quantile(sorted, 0.5)),
                sorted[0], sorted[^1], stdDev, outliers,
                // Percentages can be averaged, but their total means nothing.
                isPercent ? null : Finite(sorted.Sum()), isPercent, lowestOutlier, highestOutlier);
        }

        public static TextColumnStats Describe(string column, IEnumerable<string> values)
        {
            var groups = values.GroupBy(v => v).Select(g => new ValueCount(g.Key, g.Count())).ToList();
            return new(column, groups.Sum(g => g.Count), groups.Count,
                groups.OrderByDescending(g => g.Count).Take(3).ToList());
        }

        public static Histogram? BuildHistogram(List<double?> values)
        {
            var sorted = Sorted(values);
            if (sorted.Count == 0) return null;

            double min = sorted[0], max = sorted[^1];
            if (min == max) return new([min], [sorted.Count]);
            if (!double.IsFinite(max - min)) return null;

            // Sturges' rule for the number of bars, then a round step so edges are easy to read.
            double step = RoundStep((max - min) / (Math.Ceiling(Math.Log2(sorted.Count)) + 1));
            bool whole = sorted.All(v => v == Math.Floor(v));
            if (whole) step = Math.Max(1, Math.Ceiling(step));

            double first = Math.Floor(min / step);
            int bars = (int)Math.Floor(max / step - first + 1e-9) + 1;
            var counts = new int[bars];
            foreach (var v in sorted)
                counts[Math.Clamp((int)Math.Floor(v / step - first + 1e-9), 0, bars - 1)]++;

            // Multiplying can leave noise such as 0.30000000000000004, so trim it.
            // Whole numbers one step apart get one bar per value instead of a range.
            int edgeCount = whole && step == 1 ? bars : bars + 1;
            var edges = Enumerable.Range(0, edgeCount).Select(i => Clean((first + i) * step)).ToList();
            return new(edges, counts.ToList());
        }

        /// <summary>
        /// Groups rows by a text column, or returns null when its values are too
        /// varied to be categories (names, descriptions and so on).
        /// </summary>
        public static CategoryBreakdown? GroupBy(List<string> categories, Dictionary<string, List<double?>> numeric)
        {
            var present = categories.Where(c => c != "").ToList();
            int unique = present.Distinct().Count();
            if (unique < 2 || unique > MaxCategories || unique * 3 > present.Count * 2) return null;

            var groups = categories
                .Select((name, row) => (name: name == "" ? BlankCategory : name, row))
                .GroupBy(x => x.name, x => x.row)
                .Select(g => (Name: g.Key, Rows: g.ToList()))
                .ToList();

            return Summarize(groups, numeric);
        }

        /// <summary>
        /// Groups rows by day, month and year, in order of time. Periods without rows are kept,
        /// so a quiet month shows as a gap. A period is left out when it would give too many bars.
        /// </summary>
        public static Dictionary<string, CategoryBreakdown> GroupByPeriod(
            List<DateTime?> dates, bool hasDays, Dictionary<string, List<double?>> numeric)
        {
            var result = new Dictionary<string, CategoryBreakdown>();
            var rows = dates.Select((date, row) => (date, row)).Where(x => x.date.HasValue)
                .Select(x => (Date: x.date!.Value, Row: x.row)).ToList();
            if (rows.Count == 0) return result;
            DateTime first = rows.Min(x => x.Date), last = rows.Max(x => x.Date);

            void Add(string period, int max, Func<DateTime, int> index, Func<int, string> name)
            {
                int count = index(last) - index(first) + 1;
                if (count > max) return;
                var groups = Enumerable.Range(0, count)
                    .Select(i => (Name: name(index(first) + i), Rows: new List<int>())).ToList();
                foreach (var (date, row) in rows) groups[index(date) - index(first)].Rows.Add(row);
                result[period] = Summarize(groups, numeric);
            }

            if (hasDays)
                Add("Day", 366, d => (int)(d - DateTime.UnixEpoch).TotalDays,
                    i => DateDetector.Format(DateTime.UnixEpoch.AddDays(i)));
            Add("Month", 240, d => d.Year * 12 + d.Month - 1,
                i => DateDetector.Format(new DateTime(i / 12, i % 12 + 1, 1), hasDay: false));
            Add("Year", 201, d => d.Year, i => i.ToString(CultureInfo.InvariantCulture));
            return result;
        }

        private static CategoryBreakdown Summarize(
            List<(string Name, List<int> Rows)> groups, Dictionary<string, List<double?>> numeric)
        {
            var sums = new Dictionary<string, List<double?>>();
            var valueCounts = new Dictionary<string, List<int>>();
            foreach (var (column, values) in numeric)
            {
                sums[column] = groups.Select(g => Finite(g.Rows.Sum(r => values[r] ?? 0))).ToList();
                valueCounts[column] = groups.Select(g => g.Rows.Count(r => values[r].HasValue)).ToList();
            }

            return new(groups.Select(g => g.Name).ToList(), groups.Select(g => g.Rows.Count).ToList(),
                sums, valueCounts);
        }

        /// <summary>Number for display: 1,234.5 style, with detail suited to its size.</summary>
        public static string Format(double? value, bool isPercent = false)
        {
            if (isPercent && value.HasValue) return Format(value) + "%";
            if (value is not double v) return "—";
            double size = Math.Abs(v);
            var format = size >= 1e15 || (size > 0 && size < 0.001) ? "0.###E+0"
                : size >= 100 ? "#,##0.##"
                : size >= 1 ? "0.###"
                : "0.#####";
            return v.ToString(format, CultureInfo.InvariantCulture);
        }

        private static List<double> Sorted(List<double?> values) =>
            values.Where(v => v.HasValue).Select(v => v!.Value).Order().ToList();

        // Interpolated quantile, the same as Excel's QUARTILE.INC and MEDIAN.
        private static double Quantile(List<double> sorted, double q)
        {
            double position = (sorted.Count - 1) * q;
            int below = (int)Math.Floor(position);
            int above = Math.Min(below + 1, sorted.Count - 1);
            return sorted[below] + (sorted[above] - sorted[below]) * (position - below);
        }

        private static double RoundStep(double rough)
        {
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double lead = rough / power;
            return (lead <= 1 ? 1 : lead <= 2 ? 2 : lead <= 5 ? 5 : 10) * power;
        }

        private static double Clean(double v) =>
            double.Parse(v.ToString("G12", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        // Infinity can't be written as JSON, so an overflow becomes "no value".
        private static double? Finite(double v) => double.IsFinite(v) ? v : null;
    }
}
