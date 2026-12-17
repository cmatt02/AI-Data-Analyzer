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
                + (req.DateStats.Count == 0
                    ? $"{req.NumericColumns.Count} numeric and {req.TextColumns.Count} text."
                    : $"{req.NumericColumns.Count} numeric, {req.TextColumns.Count} text and {Count(req.DateStats.Count, "date column")}."));
            if (req.DateStats.Count > 0)
                sb.AppendLine($"{Name(req.DateStats[0].Column)} runs from {Name(req.DateStats[0].First)} to {Name(req.DateStats[0].Last)}.");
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

            // Totals per period and per category say more than single columns, so they come first.
            var findings = Findings(req);
            if (findings.Count > 0) grouped = null;

            if (skewed != null || grouped != null || findings.Count > 0)
            {
                sb.AppendLine("### What stands out");
                foreach (var finding in findings) sb.AppendLine("- " + finding);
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
                : $"- {Count(req.TotalMissingValues, "missing value")}, "
                    + (missing.Count == 1 ? $"all in {Name(missing[0].Key)}." : $"most in {Name(missing[0].Key)} ({missing[0].Value})."));
            var outliers = req.NumericStats.Where(s => s.Outliers > 0).OrderByDescending(s => s.Outliers).ToList();
            if (outliers.Count > 0)
                sb.AppendLine($"- {Name(outliers[0].Column)} has {Count(outliers[0].Outliers!.Value, "outlier")}. Check whether they are errors or real values.");
            else if (req.NumericStats.Any(s => s.Outliers.HasValue))
                sb.AppendLine("- No outliers in the numeric columns.");
            sb.AppendLine();

            var steps = new List<string>();
            var category = grouped?.Column ?? req.Breakdowns.FirstOrDefault(b => b.Kind == "category")?.By;
            if (skewed != null && category != null)
                steps.Add($"Compare {Name(skewed.Column)} across {Name(category)} with the \"Bar by category\" chart.");
            if (req.DateStats.Count > 0)
                steps.Add("Open the \"Over time\" chart to see which months are high or low.");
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

        private static List<string> Findings(InsightsRequest req)
        {
            var findings = new List<string>();

            var time = req.Breakdowns.FirstOrDefault(b => b.Kind != "category");
            var full = time?.Groups.Where(g => !g.Incomplete && g.Values.FirstOrDefault()?.Sum != null)
                .OrderByDescending(g => g.Values[0].Sum).ToList() ?? [];
            if (full.Count >= 2)
            {
                findings.Add($"{Name(full[0].Name)} is the highest {time!.Kind} for {Name(time.Main)}, with a total of "
                    + $"{DatasetStatistics.Format(full[0].Values[0].Sum)}. The lowest is {Name(full[^1].Name)}, with {DatasetStatistics.Format(full[^1].Values[0].Sum)}.");
                var partial = time.Groups.Where(g => g.Incomplete).Select(g => Name(g.Name)).ToList();
                if (partial.Count > 0)
                    findings.Add($"{string.Join(" and ", partial)} {(partial.Count == 1 ? "is" : "are")} left out of that comparison, because the file covers only part of {(partial.Count == 1 ? "it" : "them")}.");
            }

            var category = req.Breakdowns.FirstOrDefault(b => b.Kind == "category" && b.Groups.Any(g => g.Share.HasValue));
            if (category != null)
            {
                var top = category.Groups[0];
                findings.Add($"{Name(top.Name)} has the highest {Name(category.Main)} per {Name(category.By)}: "
                    + $"{DatasetStatistics.Format(top.Values.FirstOrDefault()?.Sum)}, or {DatasetStatistics.Format(Math.Round(top.Share ?? 0, 1), true)} of the total.");
            }
            return findings;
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
