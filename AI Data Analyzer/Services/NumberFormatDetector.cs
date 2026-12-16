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

        private const string Currency = @"(?<unit>rp|idr|us\$|usd|s\$|sgd|a\$|aud|eur|gbp|jpy|cny|[$\u20AC\u00A3\u00A5])";

        // The unit must touch a number (or a dash), so words such as "Rpm" are left alone.
        private static readonly Regex UnitBefore = new(
            "^" + Currency + @"\.?\s*(?=[\d.,(+\-\u2212\u2013\u2014])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnitAfter = new(
            @"(?<=[\d.,)\-])\s*(" + Currency + "|(?<unit>%))$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoCents = new(@"(?<=\d)[.,]\s*[-\u2013\u2014]+$", RegexOptions.Compiled);

        private static readonly Regex Placeholder = new(
            @"^([-\u2212\u2013\u2014]+|#?n/a|n\.a\.?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

        /// <summary>
        /// The currency or percent sign written with a number, such as "Rp", "$" or "%",
        /// or "" when there is none. Different spellings (Rp, IDR) give the same unit.
        /// </summary>
        public static string UnitOf(string value)
        {
            Simplify(value, out _, out var unit);
            return unit;
        }

        /// <summary>True for cells that stand for "no value": "-", "Rp -", "N/A" and similar.</summary>
        public static bool IsPlaceholder(string value)
        {
            // Longer text is never a placeholder, and most cells are ruled out here.
            if (value.Length > 12 || value.Length == 0 || value.Any(char.IsDigit)) return false;
            return Placeholder.IsMatch(value.Trim())
                || Placeholder.IsMatch(Simplify(value, out _, out _));
        }

        private static string StripSign(string value, out bool negative) => Simplify(value, out negative, out _);

        // Leaves only the digits and separators. Handles -5, +5, 5- and accounting style (5),
        // with a currency or percent sign on either side: Rp 5, -Rp 5, (Rp 5), Rp 5,- and 5%.
        private static string Simplify(string value, out bool negative, out string unit)
        {
            var s = value.Trim();
            negative = false;
            unit = "";
            bool signed = false;

            // A sign and a unit can come in either order, so look for each until neither is left.
            while (s.Length > 1)
            {
                if (unit == "" && TakeUnit(ref s, ref unit)) continue;

                // In "Rp 5.000,-" the dash means "no cents", not a minus.
                if (NoCents.Match(s) is { Success: true } cents)
                {
                    s = s[..cents.Index];
                    continue;
                }

                if (signed) break;
                if (s.Length > 2 && s[0] == '(' && s[^1] == ')')
                {
                    negative = true;
                    s = s[1..^1].Trim();
                }
                else if (s[0] is '-' or '+' or '\u2212')
                {
                    negative = s[0] != '+';
                    s = s[1..].Trim();
                }
                else if (s[^1] == '-')
                {
                    negative = true;
                    s = s[..^1].Trim();
                }
                else break;
                signed = true;
            }
            return s;
        }

        private static bool TakeUnit(ref string s, ref string unit)
        {
            // Plain numbers start and end with a digit, so they skip the search.
            if (char.IsDigit(s[0]) && char.IsDigit(s[^1])) return false;

            var match = UnitBefore.Match(s);
            if (!match.Success) match = UnitAfter.Match(s);
            if (!match.Success) return false;

            unit = match.Groups["unit"].Value.ToUpperInvariant() switch
            {
                "RP" or "IDR" => "Rp",
                "$" or "US$" or "USD" => "$",
                "\u20AC" or "EUR" => "EUR",
                "\u00A3" or "GBP" => "GBP",
                "S$" or "SGD" => "SGD",
                "A$" or "AUD" => "AUD",
                var other => other
            };
            s = s.Remove(match.Index, match.Length).Trim();
            return true;
        }
    }
}
