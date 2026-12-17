using System.Globalization;
using System.Text.RegularExpressions;

namespace AI_Data_Analyzer.Services
{
    public enum DayOrder
    {
        Unknown,     // no slashes seen, or every date works both ways, such as 03/04/2026
        DayFirst,    // 16/12/2026, as in Indonesia
        MonthFirst,  // 12/16/2026, as in the United States
        Mixed        // as many of one as of the other, so it can't be read safely
    }

    /// <summary>
    /// Works out whether dates put the day or the month first, and reads them. Month names
    /// may be Indonesian or English. Nothing depends on the language of the computer.
    /// </summary>
    public static class DateDetector
    {
        private const string Time = @"([\sT]+\d{1,2}[:.]\d{2}([:.]\d{2})?(\.\d+)?\s*(am|pm|wib|wita|wit|z)?)?$";
        private const string Weekday = @"^(\p{L}+,\s*)?";
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        // 16/12/2026, 16-12-26 or 16.12.2026
        private static readonly Regex Numeric = new(
            @"^(?<a>\d{1,2})(?<sep>[/\-.])(?<b>\d{1,2})\k<sep>(?<y>\d{4}|\d{2})" + Time, Options);

        // 2026-12-16
        private static readonly Regex YearFirst = new(
            @"^(?<y>\d{4})(?<sep>[/\-.])(?<m>\d{1,2})\k<sep>(?<d>\d{1,2})" + Time, Options);

        // 16 Desember 2026 or Rabu, 16-Des-26
        private static readonly Regex DayName = new(
            Weekday + @"(?<d>\d{1,2})[\s\-/.]+(?<name>\p{L}{3,})\.?[\s\-/.,]+(?<y>\d{4}|\d{2})" + Time, Options);

        // December 16, 2026
        private static readonly Regex NameDay = new(
            Weekday + @"(?<name>\p{L}{3,})\.?\s+(?<d>\d{1,2}),?\s+(?<y>\d{4})" + Time, Options);

        // Desember 2026 or Des-26, which stand for a whole month
        private static readonly Regex MonthOnly = new(
            @"^(?<name>\p{L}{3,})\.?[\s\-/']+(?<y>\d{4}|\d{2})$", Options);

        private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase);

        static DateDetector()
        {
            string[] names =
            [
                "jan januari january", "feb februari pebruari february", "mar maret march", "apr april",
                "mei may", "jun juni june", "jul juli july", "agu agt ags agust agustus aug august",
                "sep sept september", "okt oktober oct october", "nov nop november nopember",
                "des desember dec december"
            ];
            for (int i = 0; i < names.Length; i++)
                foreach (var name in names[i].Split(' ')) Months[name] = i + 1;
        }

        /// <summary>
        /// Order proven by the values themselves: a 16 can't be a month. One odd date doesn't
        /// outvote the rest; it will simply not be readable.
        /// </summary>
        public static DayOrder Detect(IEnumerable<string> values)
        {
            int dayFirst = 0, monthFirst = 0;
            foreach (var value in values)
            {
                if (!MayBeDate(value) || Numeric.Match(value.Trim()) is not { Success: true } match) continue;
                int a = Number(match, "a"), b = Number(match, "b");
                if (a > 12 && b <= 12) dayFirst++;
                if (b > 12 && a <= 12) monthFirst++;
            }
            if (dayFirst == monthFirst) return dayFirst == 0 ? DayOrder.Unknown : DayOrder.Mixed;
            return dayFirst > monthFirst ? DayOrder.DayFirst : DayOrder.MonthFirst;
        }

        /// <summary>True when a date reads differently with the day first and the month first.</summary>
        public static bool IsAmbiguous(string value) =>
            TryParse(value, DayOrder.DayFirst, out var one, out _)
            && TryParse(value, DayOrder.MonthFirst, out var other, out _) && one != other;

        /// <summary>Reads a date. hasDay is false for a whole month, which gets its first day.</summary>
        public static bool TryParse(string value, DayOrder order, out DateTime date, out bool hasDay)
        {
            date = default;
            hasDay = true;
            if (!MayBeDate(value)) return false;
            var s = value.Trim();

            if (YearFirst.Match(s) is { Success: true } iso)
                return Create(Number(iso, "y"), Number(iso, "m"), Number(iso, "d"), out date);

            if (Numeric.Match(s) is { Success: true } numeric)
            {
                if (order == DayOrder.Mixed) return false;
                int a = Number(numeric, "a"), b = Number(numeric, "b");
                return order == DayOrder.MonthFirst
                    ? Create(Year(numeric), a, b, out date)
                    : Create(Year(numeric), b, a, out date);
            }

            var named = DayName.Match(s);
            if (!named.Success) named = NameDay.Match(s);
            if (named.Success)
                return Months.TryGetValue(named.Groups["name"].Value, out int month)
                    && Create(Year(named), month, Number(named, "d"), out date);

            hasDay = false;
            var monthOnly = MonthOnly.Match(s);
            return monthOnly.Success
                && Months.TryGetValue(monthOnly.Groups["name"].Value, out int onlyMonth)
                && Create(Year(monthOnly), onlyMonth, 1, out date);
        }

        /// <summary>Date for display: 16 Dec 2026, or Dec 2026 for a whole month.</summary>
        public static string Format(DateTime date, bool hasDay = true) =>
            date.ToString(hasDay ? "d MMM yyyy" : "MMM yyyy", CultureInfo.InvariantCulture);

        // Rules out most cells before the slower patterns run.
        private static bool MayBeDate(string value) =>
            value.Length is >= 5 and <= 45 && char.IsLetterOrDigit(value[0]) && value.Any(char.IsDigit);

        private static int Number(Match match, string group) =>
            int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

        // Two digits: 26 is 2026 and 98 is 1998.
        private static int Year(Match match)
        {
            int year = Number(match, "y");
            return match.Groups["y"].Length == 4 ? year : year < 50 ? 2000 + year : 1900 + year;
        }

        private static bool Create(int year, int month, int day, out DateTime date)
        {
            date = default;
            if (year is < 1900 or > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return false;
            date = new DateTime(year, month, day);
            return true;
        }
    }
}
