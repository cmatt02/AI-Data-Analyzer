using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic.FileIO;
using System.Globalization;

namespace AI_Data_Analyzer.Controllers
{
    public class DatasetsController : Controller
    {
        [HttpGet]
        public IActionResult Upload() => View();

        private static char DetectDelimiter(string headerLine)
        {
            char[] candidates = new[] { ',', ';', '\t', '|' };

            return candidates
                .Select(d => new { d, count = headerLine.Count(c => c == d) })
                .OrderByDescending(x => x.count)
                .First().d;
        }

        /// <summary>
        /// Parses CSV content from a stream into rows of cells, correctly handling
        /// quoted fields (e.g. "Smith, John") and fields containing embedded newlines.
        /// </summary>
        private static List<string[]> ParseCsv(Stream stream, char delimiter)
        {
            var rows = new List<string[]>();

            using var parser = new TextFieldParser(stream)
            {
                TextFieldType = FieldType.Delimited,
                HasFieldsEnclosedInQuotes = true,
                TrimWhiteSpace = false
            };
            parser.SetDelimiters(delimiter.ToString());

            while (!parser.EndOfData)
            {
                var fields = parser.ReadFields();
                if (fields == null) continue;

                for (int i = 0; i < fields.Length; i++)
                    fields[i] = fields[i].Trim();

                rows.Add(fields);
            }

            return rows;
        }

        /// <summary>
        /// Reads the first worksheet of an .xlsx stream into rows of cells,
        /// producing the same shape as ParseCsv so all downstream logic is shared.
        /// Real Excel numbers are also returned in <paramref name="numbers"/>, so they are
        /// never re-read from text (where 1.234 could be mistaken for 1234).
        /// </summary>
        private static List<string[]> ParseXlsx(Stream stream, List<double?[]> numbers)
        {
            var rows = new List<string[]>();

            using var workbook = new XLWorkbook(stream);
            var sheet = workbook.Worksheets.FirstOrDefault();
            if (sheet == null) return rows;

            // RangeUsed() gives the smallest block that actually contains data,
            // ignoring trailing empty rows/columns.
            var range = sheet.RangeUsed();
            if (range == null) return rows;

            int colCount = range.ColumnCount();

            foreach (var row in range.Rows())
            {
                var cells = new string[colCount];
                var rowNumbers = new double?[colCount];
                for (int c = 1; c <= colCount; c++)
                {
                    var cell = row.Cell(c);
                    var value = cell.Value;
                    if (value.IsNumber)
                    {
                        double number = value.GetNumber();
                        rowNumbers[c - 1] = number;
                        cells[c - 1] = number.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        cells[c - 1] = cell.GetString().Trim();
                    }
                }
                rows.Add(cells);
                numbers.Add(rowNumbers);
            }

            return rows;
        }

        /// <summary>
        /// Heuristically checks whether parsed rows look like a single, clean table.
        /// Returns a human-readable reason when the layout looks unsupported
        /// (e.g. multiple side-by-side blocks, grouped/multi-row headers, mostly-empty sheets),
        /// or null when the data looks fine to profile.
        /// </summary>
        private static string? DetectUnsupportedLayout(string[] headers, List<string[]> dataRows)
        {
            if (headers.Length == 0)
                return "The file doesn't have a usable header row.";

            // 1) Too many blank header cells -> likely a grouped/multi-row header
            //    (e.g. group labels on row 1 with most cells empty).
            int blankHeaders = headers.Count(string.IsNullOrWhiteSpace);
            if (headers.Length >= 3 && blankHeaders >= headers.Length / 2.0)
                return "The header row is mostly empty. This usually means the file uses grouped or multi-row headers, which aren't supported yet. Please upload a file with a single header row.";

            // 2) Duplicate header names -> usually several tables placed side by side.
            var nonEmpty = headers.Where(h => !string.IsNullOrWhiteSpace(h))
                                  .Select(h => h.Trim().ToLowerInvariant())
                                  .ToList();
            int distinct = nonEmpty.Distinct().Count();
            if (nonEmpty.Count - distinct >= 2)
                return "Several columns share the same name, which usually means the sheet contains multiple tables placed side by side. Please upload a single table per file.";

            // 3) Mostly-empty data -> placeholder/report template rather than a dataset.
            if (dataRows.Count > 0)
            {
                long totalCells = 0, emptyCells = 0;
                foreach (var row in dataRows)
                {
                    for (int c = 0; c < headers.Length; c++)
                    {
                        totalCells++;
                        if (c >= row.Length || string.IsNullOrWhiteSpace(row[c]))
                            emptyCells++;
                    }
                }
                if (totalCells > 0 && (double)emptyCells / totalCells >= 0.8)
                    return "Most cells in this file are empty. It looks like a template or report layout rather than a simple data table. Please upload a file where each row is a complete record.";
            }

            return null;
        }

        /// <summary>
        /// Gives every column a unique, non-empty name, since columns are keyed by name later:
        /// a second "Total" becomes "Total (2)" and a blank header becomes "Column 3".
        /// </summary>
        private static string[] MakeUniqueHeaders(string[] headers, List<string> notes)
        {
            var taken = new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new string[headers.Length];

            for (int i = 0; i < headers.Length; i++)
            {
                bool blank = string.IsNullOrWhiteSpace(headers[i]);
                var baseName = blank ? $"Column {i + 1}" : headers[i];
                var name = baseName;

                // Skip names that already belong to another column in the file.
                if (blank ? taken.Contains(name) || used.Contains(name) : used.Contains(name))
                {
                    int n = 2;
                    do name = $"{baseName} ({n++})";
                    while (taken.Contains(name) || used.Contains(name));
                }

                used.Add(name);
                result[i] = name;

                if (blank)
                    notes.Add($"Column {i + 1} had no header, so it is shown as \"{name}\".");
                else if (name != headers[i])
                    notes.Add($"\"{headers[i]}\" appears more than once, so column {i + 1} is shown as \"{name}\".");
            }

            return result;
        }

        [HttpPost]
        public async Task<IActionResult> Upload(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                ModelState.AddModelError("", "Please select a CSV or Excel file.");
                return View();
            }

            var ext = Path.GetExtension(file.FileName);
            bool isCsv = string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase);
            bool isXlsx = string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase);

            if (!isCsv && !isXlsx)
            {
                ModelState.AddModelError("", "Please upload a .csv or .xlsx file.");
                return View();
            }

            // Read the upload into memory once; we never persist it to disk.
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);

            // Parse into a common shape: rows of cells. Delimiter only applies to CSV.
            char delimiter = ',';
            List<string[]> allRows;
            var excelNumbers = new List<double?[]>(); // stays empty for CSV
            try
            {
                if (isCsv)
                {
                    // Peek the first line for delimiter detection, then rewind to parse.
                    ms.Position = 0;
                    string? firstLine;
                    using (var peek = new StreamReader(ms, leaveOpen: true))
                    {
                        firstLine = await peek.ReadLineAsync();
                    }

                    if (string.IsNullOrEmpty(firstLine))
                    {
                        ModelState.AddModelError("", "CSV is empty.");
                        return View();
                    }
                    delimiter = DetectDelimiter(firstLine);

                    ms.Position = 0;
                    allRows = ParseCsv(ms, delimiter);
                }
                else
                {
                    ms.Position = 0;
                    allRows = ParseXlsx(ms, excelNumbers);
                }
            }
            catch (Exception)
            {
                ModelState.AddModelError("", "Could not parse the file. Please check its format.");
                return View();
            }

            if (allRows.Count == 0)
            {
                ModelState.AddModelError("", "The file has no data.");
                return View();
            }

            // Header + data rows
            var headers = allRows[0];
            var dataRows = allRows.Skip(1).ToList();

            // Reject layouts we can't profile meaningfully (multi-table, grouped headers, templates).
            var layoutProblem = DetectUnsupportedLayout(headers, dataRows);
            if (layoutProblem != null)
            {
                // Surfaced as a popup by the Upload view.
                TempData["UploadError"] = layoutProblem;
                ModelState.AddModelError("", layoutProblem);
                return View();
            }

            var notes = new List<string>();
            headers = MakeUniqueHeaders(headers, notes);
            allRows[0] = headers;

            // Profiling
            var missingPerColumn = headers.ToDictionary(h => h, h => 0);
            var numericColumns = new List<string>();
            var textColumns = new List<string>();

            // Real Excel numbers are used as they are; only text needs its format worked out.
            double? ExcelNumber(int row, int col) =>
                row + 1 < excelNumbers.Count ? excelNumbers[row + 1][col] : null;

            var textValues = new List<string>[headers.Length];
            var styles = new DecimalStyle[headers.Length];

            for (int col = 0; col < headers.Length; col++)
            {
                textValues[col] = new List<string>();

                for (int row = 0; row < dataRows.Count; row++)
                {
                    var cells = dataRows[row];
                    if (col >= cells.Length || string.IsNullOrWhiteSpace(cells[col]))
                        missingPerColumn[headers[col]]++;
                    else if (ExcelNumber(row, col) == null)
                        textValues[col].Add(cells[col]);
                }

                styles[col] = NumberFormatDetector.Detect(textValues[col]);
            }

            // Columns that settle their own format help decide the unclear ones.
            bool fileUsesDot = styles.Contains(DecimalStyle.Dot);
            bool fileUsesComma = styles.Contains(DecimalStyle.Comma);

            // Chart series: one slot per row, with null for missing values so that
            // every point stays on its own row.
            const int maxPoints = 100;
            int pointCount = Math.Min(dataRows.Count, maxPoints);
            var seriesLabels = Enumerable.Range(1, pointCount).Select(n => n.ToString()).ToList();
            var numericSeries = new Dictionary<string, List<double?>>();

            // Every row's value for the columns worth calculating with (IDs are left out).
            var numericValues = new Dictionary<string, List<double?>>();

            for (int col = 0; col < headers.Length; col++)
            {
                bool assumed = false;
                if (styles[col] == DecimalStyle.Unknown && NumberFormatDetector.HasAmbiguous(textValues[col]))
                {
                    if (fileUsesDot != fileUsesComma)
                    {
                        styles[col] = fileUsesDot ? DecimalStyle.Dot : DecimalStyle.Comma;
                    }
                    else
                    {
                        styles[col] = NumberFormatDetector.AssumeThousands(textValues[col]);
                        assumed = true;
                    }
                }

                bool isNumeric = missingPerColumn[headers[col]] < dataRows.Count
                    && textValues[col].All(v => NumberFormatDetector.TryParse(v, styles[col], out _));

                if (!isNumeric)
                {
                    textColumns.Add(headers[col]);
                    if (styles[col] == DecimalStyle.Mixed)
                        notes.Add($"\"{headers[col]}\" mixes decimal commas and decimal dots, so it is treated as text.");
                    continue;
                }

                numericColumns.Add(headers[col]);

                // Show how separators were read, so a wrong guess is visible.
                var example = textValues[col].FirstOrDefault(v => v.Contains('.') || v.Contains(','));
                if (example != null && NumberFormatDetector.TryParse(example, styles[col], out var exampleValue))
                {
                    var reading = exampleValue.ToString(CultureInfo.InvariantCulture);
                    if (assumed)
                        notes.Add($"\"{headers[col]}\": {example} is read as {reading}. This is a guess, because the file doesn't make the format clear.");
                    else if (example != reading)
                        notes.Add($"\"{headers[col]}\": {example} is read as {reading}.");
                }

                var values = new List<double?>(dataRows.Count);
                for (int row = 0; row < dataRows.Count; row++)
                {
                    var cells = dataRows[row];
                    double? value = ExcelNumber(row, col);
                    if (value == null && col < cells.Length
                        && NumberFormatDetector.TryParse(cells[col], styles[col], out var parsed))
                        value = parsed;
                    values.Add(value);
                }

                if (DatasetStatistics.LooksLikeId(headers[col], values))
                {
                    notes.Add($"\"{headers[col]}\" looks like a row number or ID, so it is left out of the statistics and charts.");
                    continue;
                }

                numericValues[headers[col]] = values;
                numericSeries[headers[col]] = values.Take(pointCount).ToList();
            }

            // Statistics and chart summaries
            var numericStats = new List<NumericColumnStats>();
            var histograms = new Dictionary<string, Histogram>();
            foreach (var (name, values) in numericValues)
            {
                numericStats.Add(DatasetStatistics.Describe(name, values));
                if (DatasetStatistics.BuildHistogram(values) is { } histogram)
                    histograms[name] = histogram;
            }

            var textStats = new List<TextColumnStats>();
            var categories = new Dictionary<string, CategoryBreakdown>();
            for (int col = 0; col < headers.Length; col++)
            {
                if (!textColumns.Contains(headers[col])) continue;

                var cells = dataRows
                    .Select(r => col < r.Length && !string.IsNullOrWhiteSpace(r[col]) ? r[col] : "")
                    .ToList();
                textStats.Add(DatasetStatistics.Describe(headers[col], cells.Where(c => c != "")));
                if (DatasetStatistics.GroupBy(cells, numericValues) is { } breakdown)
                    categories[headers[col]] = breakdown;
            }

            // Default selection (avoid "time" if possible)
            var selected = numericValues.Keys.FirstOrDefault(c => !c.Equals("time", StringComparison.OrdinalIgnoreCase))
                           ?? numericValues.Keys.FirstOrDefault()
                           ?? "";

            var vm = new DatasetDetailsViewModel
            {
                OriginalFileName = file.FileName,
                StoredFileName = "",
                RowCount = dataRows.Count,
                ColumnCount = headers.Length,
                Headers = headers.ToList(),
                PreviewRows = allRows.Take(Math.Min(allRows.Count, 6)).ToList(),

                MissingValuesPerColumn = missingPerColumn,
                TotalMissingValues = missingPerColumn.Values.Sum(),
                NumericColumns = numericColumns,
                TextColumns = textColumns,

                NumericStats = numericStats,
                TextStats = textStats,
                Histograms = histograms,
                Categories = categories,

                SeriesLabels = seriesLabels,
                NumericSeries = numericSeries,
                SelectedChartColumn = selected,
                ReadingNotes = notes
            };

            return View("Details", vm);
        }
    }
}