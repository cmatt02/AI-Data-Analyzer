using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AI_Data_Analyzer.Controllers
{
    public class DatasetsController : Controller
    {
        public const int MaxFileMegabytes = 10;
        private const long MaxFileBytes = MaxFileMegabytes * 1024L * 1024;

        // The whole request is a little larger than the file. Anything beyond this is cut off.
        private const int MaxRequestBytes = (MaxFileMegabytes + 2) * 1024 * 1024;

        // A column counts as numeric (or as dates) when at least this share of its values can be read.
        private const double MostlyNumeric = 0.8;

        // Debit and credit: each row of a journal fills one of the two.
        private static readonly Regex DebitName = new(@"^(debit|debet)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CreditName = new(@"^(credit|kredit)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [HttpGet]
        public IActionResult Upload() => View();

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

        /// <summary>Reads the upload into memory once. It is never written to disk.</summary>
        private static async Task<RawSheet> ReadUpload(IFormFile? file, string? sheet)
        {
            if (file == null || file.Length == 0)
                throw new SheetException("Please select a CSV or Excel file.");
            if (file.Length > MaxFileBytes)
                throw new SheetException($"This file is too large. The limit is {MaxFileMegabytes} MB.");

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext != ".csv" && ext != ".xlsx")
                throw new SheetException("Please upload a .csv or .xlsx file.");

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            try
            {
                return SheetReader.Read(ms, ext == ".xlsx", sheet);
            }
            catch (Exception ex) when (ex is not SheetException)
            {
                throw new SheetException("Could not parse the file. Please check its format.");
            }
        }

        /// <summary>
        /// Shows the top of a sheet and where the column names seem to be, so the person
        /// can correct it before analyzing.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MemoryBufferThreshold = MaxRequestBytes, MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<IActionResult> Inspect(IFormFile? file, string? sheet)
        {
            const int maxColumns = 15;
            try
            {
                var raw = await ReadUpload(file, sheet);
                int width = raw.Rows.Max(r => r.Cells.Length);
                return Json(new
                {
                    sheets = raw.SheetNames,
                    sheet = raw.SheetName,
                    headerRow = raw.Rows[raw.HeaderIndex].Number,
                    moreColumns = Math.Max(0, width - maxColumns),
                    rows = raw.Rows.Take(Math.Max(10, raw.HeaderIndex + 4)).Select(r => new
                    {
                        number = r.Number,
                        cells = Enumerable.Range(0, Math.Min(width, maxColumns)).Select(c => r.Cell(c))
                    })
                });
            }
            catch (SheetException ex)
            {
                // Sheet names are still useful when only the chosen sheet is empty.
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxRequestBytes)]
        // By default, ASP.NET writes uploads over 64 KB to a temporary file. Raising the
        // threshold keeps the whole upload in memory, as the app promises.
        [RequestFormLimits(MemoryBufferThreshold = MaxRequestBytes, MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<IActionResult> Upload(IFormFile? file, string? sheet, int? headerRow, bool keepTotals = false)
        {
            CleanTable table;
            try
            {
                table = SheetReader.Clean(await ReadUpload(file, sheet), headerRow, skipTotals: !keepTotals);
            }
            catch (SheetException ex)
            {
                ModelState.AddModelError("", ex.Message);
                return View();
            }

            var headers = table.Headers;
            var dataRows = table.Rows.Select(r => r.Cells).ToList();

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
            notes.AddRange(table.Notes);
            headers = MakeUniqueHeaders(headers, notes);

            // "-" and "N/A" mean there is no value. The preview still shows them as written.
            var previewRows = dataRows.Take(5).Prepend(headers).ToList();
            int placeholders = 0;
            dataRows = dataRows.Select(cells => cells.Select(cell =>
            {
                if (!NumberFormatDetector.IsPlaceholder(cell)) return cell;
                placeholders++;
                return "";
            }).ToArray()).ToList();
            if (placeholders > 0)
                notes.Add($"{placeholders} {(placeholders == 1 ? "cell" : "cells")} with \"-\" or \"N/A\" {(placeholders == 1 ? "is" : "are")} treated as empty.");

            // Profiling
            var missingPerColumn = headers.ToDictionary(h => h, h => 0);
            var numericColumns = new List<string>();
            var textColumns = new List<string>();

            // Real Excel numbers are used as they are; only text needs its format worked out.
            double? ExcelNumber(int row, int col) => table.Rows[row].ExcelNumber(col);

            // In a journal, an empty debit next to a filled credit is normal, not missing.
            var debit = Enumerable.Range(0, headers.Length).Where(c => DebitName.IsMatch(headers[c])).ToList();
            var credit = Enumerable.Range(0, headers.Length).Where(c => CreditName.IsMatch(headers[c])).ToList();
            bool isJournal = debit.Count == 1 && credit.Count == 1;
            bool IsOtherSideFilled(string[] cells, int col)
            {
                if (!isJournal || (col != debit[0] && col != credit[0])) return false;
                int other = col == debit[0] ? credit[0] : debit[0];
                return other < cells.Length && cells[other] != "";
            }
            if (isJournal)
                notes.Add($"Each row fills either \"{headers[debit[0]]}\" or \"{headers[credit[0]]}\", so the empty one isn't counted as missing.");

            var textValues = new List<string>[headers.Length];
            var styles = new DecimalStyle[headers.Length];

            for (int col = 0; col < headers.Length; col++)
            {
                textValues[col] = new List<string>();

                for (int row = 0; row < dataRows.Count; row++)
                {
                    var cells = dataRows[row];
                    if (col >= cells.Length || string.IsNullOrWhiteSpace(cells[col]))
                    {
                        if (!IsOtherSideFilled(cells, col)) missingPerColumn[headers[col]]++;
                    }
                    else if (ExcelNumber(row, col) == null)
                        textValues[col].Add(cells[col]);
                }

                styles[col] = NumberFormatDetector.Detect(textValues[col]);
            }

            // The same for dates: 16/12/2026 shows that the day comes first.
            var dayOrders = textValues.Select(DateDetector.Detect).ToArray();
            bool fileIsDayFirst = dayOrders.Contains(DayOrder.DayFirst);
            bool fileIsMonthFirst = dayOrders.Contains(DayOrder.MonthFirst);

            var yearColumns = new List<string>();
            // Phone numbers, emails, ID numbers and customer codes. Their values are never sent to the AI.
            var privateColumns = headers.Where(DatasetStatistics.HasPrivateName).ToHashSet();
            var dateStats = new List<DateColumnStats>();
            var dateValues = new Dictionary<string, (List<DateTime?> Dates, bool HasDays)>();

            // Reads the column as dates, or returns false when it holds something else.
            bool AddDates(int col)
            {
                var texts = textValues[col];
                var order = dayOrders[col];
                bool assumed = false;
                if (order == DayOrder.Unknown)
                {
                    assumed = fileIsDayFirst == fileIsMonthFirst;
                    order = !assumed && fileIsMonthFirst ? DayOrder.MonthFirst : DayOrder.DayFirst;
                }

                // Real numbers in the column mean these aren't dates.
                int filled = dataRows.Count(r => col < r.Length && !string.IsNullOrWhiteSpace(r[col]));
                if (texts.Count == 0 || texts.Count < filled) return false;

                var dates = new List<DateTime?>(dataRows.Count);
                var unreadable = new List<string>();
                bool hasDays = false;
                string? ambiguous = null, slashed = null;
                foreach (var cells in dataRows)
                {
                    DateTime? date = null;
                    if (col < cells.Length && !string.IsNullOrWhiteSpace(cells[col]))
                    {
                        if (DateDetector.TryParse(cells[col], order, out var parsed, out bool hasDay))
                        {
                            date = parsed;
                            hasDays |= hasDay;
                            if (slashed == null && cells[col].IndexOfAny(['/', '.']) >= 0) slashed = cells[col];
                            if (ambiguous == null && DateDetector.IsAmbiguous(cells[col])) ambiguous = cells[col];
                        }
                        else
                        {
                            unreadable.Add(cells[col]);
                            // Most text columns stop here after a few rows.
                            if (filled - unreadable.Count < filled * MostlyNumeric) break;
                        }
                    }
                    dates.Add(date);
                }

                int readable = filled - unreadable.Count;
                if (readable < filled * MostlyNumeric || (unreadable.Count > 0 && readable < 4))
                {
                    if (order == DayOrder.Mixed)
                        notes.Add($"\"{headers[col]}\" mixes dates with the day first and the month first, so it is treated as text.");
                    return false;
                }

                // Show how dates were read, so a wrong guess is visible.
                if ((ambiguous ?? slashed) is { } example && DateDetector.TryParse(example, order, out var shown, out bool shownDay))
                    notes.Add($"\"{headers[col]}\": {example} is read as {DateDetector.Format(shown, shownDay)}."
                        + (assumed && ambiguous != null ? " This is a guess, because the file doesn't show whether the day or the month comes first." : ""));
                AddUnreadableNote(col, unreadable, "a date");

                DateTime first = dates.Min()!.Value, last = dates.Max()!.Value;
                dateStats.Add(new(headers[col], readable, DateDetector.Format(first, hasDays),
                    DateDetector.Format(last, hasDays), hasDays ? (last - first).Days + 1 : 0));
                dateValues[headers[col]] = (dates, hasDays);
                return true;
            }

            var unreadablePerColumn = new Dictionary<string, int>();
            void AddUnreadableNote(int col, List<string> unreadable, string kind)
            {
                if (unreadable.Count == 0) return;
                unreadablePerColumn[headers[col]] = unreadable.Count;
                var listed = string.Join(", ", unreadable.Distinct().Take(3).Select(v => $"\"{(v.Length > 30 ? v[..30] + "…" : v)}\""));
                notes.Add($"\"{headers[col]}\": {unreadable.Count} {(unreadable.Count == 1 ? "value" : "values")} couldn't be read as {kind} and {(unreadable.Count == 1 ? "is" : "are")} left out ({listed}).");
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

            var percentColumns = new HashSet<string>();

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

                // A few unreadable cells shouldn't cost a numeric column its statistics.
                var unreadable = textValues[col]
                    .Where(v => !NumberFormatDetector.TryParse(v, styles[col], out _)).ToList();
                int excelNumbers = Enumerable.Range(0, dataRows.Count).Count(row => ExcelNumber(row, col) != null);
                int filled = excelNumbers + textValues[col].Count;
                int readable = filled - unreadable.Count;
                bool isNumeric = readable > 0
                    && (unreadable.Count == 0 || (readable >= 4 && readable >= filled * MostlyNumeric));

                // Adding rupiah to dollars, or 12% to 0.12, would give a meaningless total.
                bool IsExcelPercent(int row) => ExcelNumber(row, col) != null && dataRows[row][col].EndsWith('%');
                var units = textValues[col].Except(unreadable).Select(NumberFormatDetector.UnitOf).ToHashSet();
                if (Enumerable.Range(0, dataRows.Count).Any(IsExcelPercent)) units.Add("%");
                bool mixesUnits = units.Count(u => u != "") > 1;
                bool mixesPercent = units.Contains("%") && (
                    Enumerable.Range(0, dataRows.Count).Any(row => ExcelNumber(row, col) is double n && n != 0 && !IsExcelPercent(row))
                    || textValues[col].Any(v => NumberFormatDetector.UnitOf(v) == ""
                        && NumberFormatDetector.TryParse(v, styles[col], out var n) && n != 0));
                if (isNumeric && (mixesUnits || mixesPercent))
                {
                    textColumns.Add(headers[col]);
                    notes.Add(mixesUnits
                        ? $"\"{headers[col]}\" mixes units ({string.Join(", ", units.Where(u => u != ""))}), so it is treated as text."
                        : $"\"{headers[col]}\" mixes percentages with plain numbers, so it is treated as text.");
                    continue;
                }

                if (!isNumeric)
                {
                    if (AddDates(col)) continue;

                    textColumns.Add(headers[col]);
                    if (styles[col] == DecimalStyle.Mixed)
                        notes.Add($"\"{headers[col]}\" mixes decimal commas and decimal dots, so it is treated as text.");
                    else if (readable * 2 >= filled && readable > 0)
                        notes.Add($"\"{headers[col]}\" is treated as text, because only {readable} of its {filled} values are numbers.");
                    continue;
                }

                if (DatasetStatistics.LooksLikeCode(headers[col], Enumerable.Range(0, dataRows.Count).Select(row => ExcelNumber(row, col))))
                {
                    textColumns.Add(headers[col]);
                    notes.Add($"\"{headers[col]}\" holds codes, so it is used for grouping and not added up.");
                    continue;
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

                bool isYear = DatasetStatistics.LooksLikeYear(headers[col], values);
                if (isYear || DatasetStatistics.LooksLikePhoneOrCode(headers[col], textValues[col], values))
                {
                    textColumns.Add(headers[col]);
                    if (isYear) yearColumns.Add(headers[col]);
                    else privateColumns.Add(headers[col]);
                    notes.Add(isYear
                        ? $"\"{headers[col]}\" holds years, so it is used for grouping and not added up."
                        : $"\"{headers[col]}\" holds phone numbers or codes, so it is treated as text and not added up.");
                    continue;
                }

                numericColumns.Add(headers[col]);
                if (units.Contains("%")) percentColumns.Add(headers[col]);

                // Show how separators were read, so a wrong guess is visible.
                var example = textValues[col].FirstOrDefault(v =>
                    (v.Contains('.') || v.Contains(',') || NumberFormatDetector.UnitOf(v) != "")
                    && NumberFormatDetector.TryParse(v, styles[col], out _));
                if (example != null && NumberFormatDetector.TryParse(example, styles[col], out var exampleValue))
                {
                    var reading = exampleValue.ToString(CultureInfo.InvariantCulture)
                        + (units.Contains("%") ? "%" : "");
                    if (assumed)
                        notes.Add($"\"{headers[col]}\": {example} is read as {reading}. This is a guess, because the file doesn't make the format clear.");
                    else if (example != reading)
                        notes.Add($"\"{headers[col]}\": {example} is read as {reading}.");
                }

                if (DatasetStatistics.LooksLikeId(headers[col], values))
                {
                    notes.Add($"\"{headers[col]}\" looks like a row number or ID, so it is left out of the statistics and charts.");
                    continue;
                }

                AddUnreadableNote(col, unreadable, "a number");

                numericValues[headers[col]] = values;
                numericSeries[headers[col]] = values.Take(pointCount).ToList();
            }

            // Statistics and chart summaries
            var numericStats = new List<NumericColumnStats>();
            var histograms = new Dictionary<string, Histogram>();
            foreach (var (name, values) in numericValues)
            {
                numericStats.Add(DatasetStatistics.Describe(name, values, percentColumns.Contains(name)));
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

            var timelines = dateValues.ToDictionary(d => d.Key,
                d => DatasetStatistics.GroupByPeriod(d.Value.Dates, d.Value.HasDays, numericValues));

            // Whole months ("Desember 2026") are always complete, so they get no date range.
            var dateRanges = dateValues.Where(d => d.Value.HasDays).ToDictionary(d => d.Key,
                d => (d.Value.Dates.Min()!.Value, d.Value.Dates.Max()!.Value));
            var breakdowns = InsightsBreakdowns.Build(
                numericStats, categories, timelines, dateRanges, yearColumns, privateColumns);

            // A column such as "Mobile" can also hold sales. Amounts aren't private.
            privateColumns.ExceptWith(numericValues.Keys);

            // Default selection (avoid "time" if possible)
            var selected = numericValues.Keys.FirstOrDefault(c => !c.Equals("time", StringComparison.OrdinalIgnoreCase))
                           ?? numericValues.Keys.FirstOrDefault()
                           ?? "";

            var vm = new DatasetDetailsViewModel
            {
                OriginalFileName = file!.FileName,
                StoredFileName = "",
                RowCount = dataRows.Count,
                ColumnCount = headers.Length,
                Headers = headers.ToList(),
                PreviewRows = previewRows,
                OptionalColumns = isJournal ? [headers[debit[0]], headers[credit[0]]] : [],

                MissingValuesPerColumn = missingPerColumn,
                TotalMissingValues = missingPerColumn.Values.Sum(),
                NumericColumns = numericColumns,
                TextColumns = textColumns,
                DateColumns = dateStats.Select(s => s.Column).ToList(),
                YearColumns = yearColumns,

                NumericStats = numericStats,
                TextStats = textStats,
                DateStats = dateStats,
                Histograms = histograms,
                Categories = categories,
                Timelines = timelines,
                Breakdowns = breakdowns,
                UnreadablePerColumn = unreadablePerColumn,
                InsightRows = previewRows.Select((cells, row) => row == 0 ? cells
                    : cells.Select((cell, col) => col < headers.Length && cell != "" && privateColumns.Contains(headers[col])
                        ? "(not sent)" : cell).ToArray()).ToList(),
                InsightTextStats = textStats.Select(s => privateColumns.Contains(s.Column) ? s with { MostCommon = [] } : s).ToList(),

                SeriesLabels = seriesLabels,
                NumericSeries = numericSeries,
                SelectedChartColumn = selected,
                ReadingNotes = notes
            };

            return View("Details", vm);
        }
    }
}