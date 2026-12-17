using AI_Data_Analyzer.Services;

namespace AI_Data_Analyzer.Models
{
    // Posted from the Details page. Only summary data and a few sample rows are sent,
    // never the full raw file.
    public class InsightsRequest
    {
        public string FileName { get; set; } = "";
        public int RowCount { get; set; }
        public int ColumnCount { get; set; }
        public int TotalMissingValues { get; set; }
        public List<string> NumericColumns { get; set; } = new();
        public List<string> TextColumns { get; set; } = new();
        public Dictionary<string, int> MissingValuesPerColumn { get; set; } = new();
        public Dictionary<string, int> UnreadablePerColumn { get; set; } = new();

        // Calculated from every row. ID-like columns are not included.
        public List<NumericColumnStats> NumericStats { get; set; } = new();
        public List<TextColumnStats> TextStats { get; set; } = new();
        public List<DateColumnStats> DateStats { get; set; } = new();

        // Totals per category and per period, for the most useful columns.
        public List<Breakdown> Breakdowns { get; set; } = new();

        // Header + a few sample rows, split into cells, for light context.
        public List<string[]> SampleRows { get; set; } = new();
    }
}
