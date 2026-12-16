using System.Text;
using AI_Data_Analyzer.Models;

namespace AI_Data_Analyzer.Services
{
    /// <summary>
    /// Stands in for the AI in demo mode: fills fixed sentences with the file's real
    /// statistics. It always says so, so nobody mistakes it for AI output.
    /// </summary>
    public static class DemoInsights
    {
        public static string Build(InsightsRequest req)
        {
            var sb = new StringBuilder();
            sb.AppendLine("*Demo mode: this text was filled in from your file's statistics using a fixed template. No AI was used.*");
            sb.AppendLine();

            sb.AppendLine("### What's in the file");
            sb.AppendLine($"{Name(req.FileName)} has {Count(req.RowCount, "row")} and {Count(req.ColumnCount, "column")}: "
                + $"{req.NumericColumns.Count} numeric and {req.TextColumns.Count} text.");
            sb.AppendLine();

            // The most skewed column is usually the most interesting one to mention.
            var skewed = req.NumericStats
                .Where(s => s.Mean.HasValue && s.Median.HasValue && s.StdDev > 0)
                .OrderByDescending(s => Math.Abs(s.Mean!.Value - s.Median!.Value) / s.StdDev!.Value)
                .FirstOrDefault();
            var grouped = req.TextStats
                .Where(s => s.Unique > 1 && s.Unique < s.Count && s.MostCommon.Count > 0)
                .OrderBy(s => s.Unique)
                .FirstOrDefault();

            if (skewed != null || grouped != null)
            {
                sb.AppendLine("### What stands out");
                if (skewed != null)
                    sb.AppendLine($"- {Name(skewed.Column)} ranges from {Number(skewed.Min, skewed)} to {Number(skewed.Max, skewed)}, "
                        + $"with a mean of {Number(skewed.Mean, skewed)} and a median of {Number(skewed.Median, skewed)}.");
                if (grouped != null)
                {
                    // Several values can share first place, so "most common" would be wrong.
                    var top = grouped.MostCommon[0];
                    bool tied = grouped.MostCommon.Count(v => v.Count == top.Count) > 1;
                    sb.AppendLine($"- {Name(grouped.Column)} has {grouped.Unique} different values. "
                        + (tied ? $"No single value is the most common; the highest count is {top.Count}."
                                : $"The most common is {Name(top.Value)}, with {Count(top.Count, "row")}."));
                }
                sb.AppendLine();
            }

            sb.AppendLine("### Data quality");
            var missing = req.MissingValuesPerColumn.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ToList();
            sb.AppendLine(missing.Count == 0
                ? "- No missing values."
                : $"- {Count(req.TotalMissingValues, "missing value")}, most in {Name(missing[0].Key)} ({missing[0].Value}).");
            var outliers = req.NumericStats.Where(s => s.Outliers > 0).OrderByDescending(s => s.Outliers).ToList();
            if (outliers.Count > 0)
                sb.AppendLine($"- {Name(outliers[0].Column)} has {Count(outliers[0].Outliers!.Value, "outlier")}. Check whether they are errors or real values.");
            else if (req.NumericStats.Any(s => s.Outliers.HasValue))
                sb.AppendLine("- No outliers in the numeric columns.");
            sb.AppendLine();

            var steps = new List<string>();
            if (skewed != null && grouped != null)
                steps.Add($"Compare {Name(skewed.Column)} across {Name(grouped.Column)} with the \"Bar by category\" chart.");
            if (skewed != null)
                steps.Add($"Open the histogram of {Name(skewed.Column)} to see how its values are spread.");
            if (missing.Count > 0)
                steps.Add($"Decide how to handle the gaps in {Name(missing[0].Key)} before drawing conclusions.");
            if (steps.Count > 0)
            {
                sb.AppendLine("### Next steps");
                for (int i = 0; i < steps.Count; i++)
                    sb.AppendLine($"{i + 1}. {steps[i]}");
            }

            return sb.ToString().Trim();
        }

        private static string Number(double? value, NumericColumnStats column) =>
            DatasetStatistics.Format(value, column.IsPercent);

        private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

        // Code formatting stops names such as a*b from being read as Markdown.
        private static string Name(string text)
        {
            text = string.Join(' ', text.Replace('`', '\'').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return $"`{(text.Length > 60 ? text[..60] + "…" : text)}`";
        }
    }
}
