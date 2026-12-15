using System.Globalization;
using System.Text.RegularExpressions;

namespace AI_Data_Analyzer.Services
{
    public enum DecimalStyle
    {
        Unknown,  // no separators seen, or nothing that settles the question
        Dot,      // 1,234.5
        Comma,    // 1.234,5
        Mixed     // both styles in one column, so it can't be read safely
    }

    /// <summary>
    /// Works out whether text numbers use a decimal dot (1,234.5) or a decimal comma
    /// (1.234,5, as in Indonesia), and parses them strictly in that style.
    /// </summary>
    public static class NumberFormatDetector
    {
        private static readonly Regex DotNumber = new(
            @"^(\d{1,3}(,\d{3})+|\d+)?(\.\d*)?(e[+-]?\d+)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CommaNumber = new(
            @"^(\d{1,3}(\.\d{3})+|\d+)?(,\d*)?(e[+-]?\d+)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // One separator followed by exactly three digits: 1.500 could be 1500 or 1.5.
        private static readonly Regex Ambiguous = new(@"^[1-9]\d{0,2}[.,]\d{3}$", RegexOptions.Compiled);

        /// <summary>Style proven by the values themselves; ambiguous values are ignored.</summary>
        public static DecimalStyle Detect(IEnumerable<string> values)
        {
            bool dot = false, comma = false;

            foreach (var value in values)
            {
                var s = StripSign(value, out _);
                if (Ambiguous.IsMatch(s)) continue;

                bool fitsDot = IsNumber(s, DotNumber);
                bool fitsComma = IsNumber(s, CommaNumber);

                if (fitsDot && !fitsComma) dot = true;
                if (fitsComma && !fitsDot) comma = true;
            }

            if (dot && comma) return DecimalStyle.Mixed;
            if (dot) return DecimalStyle.Dot;
            if (comma) return DecimalStyle.Comma;
            return DecimalStyle.Unknown;
        }

        /// <summary>
        /// Last resort when nothing in the file settles it: treat the separator as a
        /// thousands separator, so 1.500 (and 1,500) is read as 1500.
        /// </summary>
        public static DecimalStyle AssumeThousands(IEnumerable<string> values)
        {
            bool dot = false, comma = false;

            foreach (var value in values)
            {
                var s = StripSign(value, out _);
                if (!Ambiguous.IsMatch(s)) continue;
                if (s.Contains('.')) comma = true; else dot = true;
            }

            if (dot && comma) return DecimalStyle.Mixed;
            return dot ? DecimalStyle.Dot : DecimalStyle.Comma;
        }

        public static bool HasAmbiguous(IEnumerable<string> values) =>
            values.Any(v => Ambiguous.IsMatch(StripSign(v, out _)));

        public static bool TryParse(string value, DecimalStyle style, out double number)
        {
            number = 0;
            if (style == DecimalStyle.Mixed) return false;

            var s = StripSign(value, out bool negative);
            bool isComma = style == DecimalStyle.Comma;
            if (!IsNumber(s, isComma ? CommaNumber : DotNumber)) return false;

            s = isComma ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");

            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                || !double.IsFinite(number))
                return false;

            if (negative) number = -number;
            return true;
        }

        private static bool IsNumber(string s, Regex pattern) =>
            s.Length > 0 && char.IsDigit(s[0] is '.' or ',' && s.Length > 1 ? s[1] : s[0]) && pattern.IsMatch(s);

        // Handles -5, +5, 5- and accounting style (5).
        private static string StripSign(string value, out bool negative)
        {
            var s = value.Trim();
            negative = false;

            if (s.Length > 2 && s[0] == '(' && s[^1] == ')')
            {
                negative = true;
                return s[1..^1].Trim();
            }
            if (s.Length > 1 && s[0] is '-' or '+')
            {
                negative = s[0] == '-';
                return s[1..].Trim();
            }
            if (s.Length > 1 && s[^1] == '-')
            {
                negative = true;
                return s[..^1].Trim();
            }
            return s;
        }
    }
}
