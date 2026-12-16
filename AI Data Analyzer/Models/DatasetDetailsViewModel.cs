using AI_Data_Analyzer.Services;

namespace AI_Data_Analyzer.Models
{
    public class DatasetDetailsViewModel
    {
        public string OriginalFileName { get; set; } = "";
        public string StoredFileName { get; set; } = "";

        public int RowCount { get; set; }
        public int ColumnCount { get; set; }

        public List<string> Headers { get; set; } = new();

        // Header + first rows, already split into cells — safe for quoted-comma fields.
        public List<string[]> PreviewRows { get; set; } = new();

        // Columns where an empty cell is normal, such as debit next to a filled credit.
        public List<string> OptionalColumns { get; set; } = new();

        public int TotalMissingValues { get; set; }
        public Dictionary<string, int> MissingValuesPerColumn { get; set; } = new();
        public List<string> NumericColumns { get; set; } = new();
        public string SelectedChartColumn { get; set; } = "";
        public List<string> TextColumns { get; set; } = new();
        // Statistics, calculated from every row.
        public List<NumericColumnStats> NumericStats { get; set; } = new();
        public List<TextColumnStats> TextStats { get; set; } = new();

        // Chart data, keyed by column name.
        public Dictionary<string, Histogram> Histograms { get; set; } = new();
        public Dictionary<string, CategoryBreakdown> Categories { get; set; } = new();

        // Line chart, first rows only. One entry per row; null means the value is missing.
        public Dictionary<string, List<double?>> NumericSeries { get; set; } = new();
        public List<string> SeriesLabels { get; set; } = new();
        // How unclear headers and number formats were interpreted, shown to the user.
        public List<string> ReadingNotes { get; set; } = new();
    }
}