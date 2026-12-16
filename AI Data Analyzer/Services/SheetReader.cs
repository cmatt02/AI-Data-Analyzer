using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.VisualBasic.FileIO;

namespace AI_Data_Analyzer.Services
{
    /// <summary>A problem with the file that the person can act on. The message is shown to them.</summary>
    public class SheetException(string message) : Exception(message);

    /// <summary>One row as it is in the file. Number is the row number shown in Excel.</summary>
    public class SheetRow
    {
        public required int Number { get; init; }
        public required string[] Cells { get; init; }

        // Real Excel numbers, kept so they are never re-read from text (where 1.234
        // could be mistaken for 1234). Always empty for CSV.
        public required double?[] Numbers { get; init; }
        public bool Hidden { get; init; }

        public string Cell(int col) => col < Cells.Length ? Cells[col] : "";
        public double? ExcelNumber(int col) => col < Numbers.Length ? Numbers[col] : null;
        public int Filled => Cells.Count(c => c != "");
    }

    /// <summary>A whole sheet, including any titles above the table.</summary>
    public record RawSheet(List<string> SheetNames, string SheetName, List<SheetRow> Rows, int HeaderIndex);

    /// <summary>The table found in a sheet, ready to analyze.</summary>
    public record CleanTable(string[] Headers, List<SheetRow> Rows, List<string> Notes);

    /// <summary>
    /// Reads CSV and Excel files, finds the row with the column names, and removes rows
    /// that aren't records. Everything happens in memory.
    /// </summary>
    public static class SheetReader
    {
        // .xlsx files are compressed, so a small upload can unpack to something huge.
        private const long MaxUnpackedBytes = 150L * 1024 * 1024;
        private const long MaxCells = 2_000_000;

        // Column names are expected within this many rows from the top.
        private const int HeaderSearchRows = 40;

        private static readonly Regex TotalLabel = new(
            @"^((grand|sub)[\s-]*)?(total|jumlah)\b|^(saldo akhir|ending balance|closing balance)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TotalOnly = new(
            @"^((grand|sub)[\s-]*)?(total|jumlah)\s*:?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static RawSheet Read(MemoryStream file, bool isExcel, string? sheetName)
        {
            file.Position = 0;
            var raw = isExcel ? ReadExcel(file, sheetName) : ReadCsv(file);
            if (raw.Rows.All(r => r.Filled == 0))
                throw new SheetException(raw.SheetNames.Count > 1
                    ? $"The sheet \"{raw.SheetName}\" has no data. Please choose another sheet."
                    : "The file has no data.");
            return raw;
        }

        // ---- Reading ----

        private static RawSheet ReadCsv(MemoryStream file)
        {
            char delimiter = DetectDelimiter(file);
            file.Position = 0;

            var rows = new List<SheetRow>();
            long cellCount = 0;
            using var parser = new TextFieldParser(file)
            {
                TextFieldType = FieldType.Delimited,
                HasFieldsEnclosedInQuotes = true,
                TrimWhiteSpace = false
            };
            parser.SetDelimiters(delimiter.ToString());

            while (!parser.EndOfData)
            {
                string[]? fields;
                try { fields = parser.ReadFields(); }
                catch (MalformedLineException)
                {
                    var text = (parser.ErrorLine ?? "").Split('\n')[0].Trim();
                    if (text.Length > 60) text = text[..60] + "…";
                    throw new SheetException($"Line {parser.ErrorLineNumber} has a quotation mark (\") in the wrong place. "
                        + $"Remove the quotation mark, or write it twice (\"\") if it belongs to the text, then upload the file again. The line is: {text}");
                }
                if (fields == null) continue;
                CheckSize(cellCount += fields.Length);
                rows.Add(new SheetRow
                {
                    Number = rows.Count + 1,
                    Cells = fields.Select(f => f.Trim()).ToArray(),
                    Numbers = []
                });
            }

            return new RawSheet([], "", rows, FindHeader(rows));
        }

        // In a table, every row has the same number of separators. Commas in a title or in
        // numbers such as 1,5 don't repeat that regularly, so the steadiest separator wins.
        private static char DetectDelimiter(MemoryStream file)
        {
            file.Position = 0;
            using var reader = new StreamReader(file, leaveOpen: true);
            var lines = new List<string>();
            while (lines.Count < HeaderSearchRows && reader.ReadLine() is { } line) lines.Add(line);

            // The comma comes last, because on a tie it is more likely a decimal comma.
            var best = new[] { ';', '\t', '|', ',' }
                .Select(d => (Delimiter: d, Steady: lines.Select(l => CountOutsideQuotes(l, d))
                    .Where(n => n > 0).GroupBy(n => n).Select(g => g.Count()).DefaultIfEmpty().Max()))
                .MaxBy(x => x.Steady);
            return best.Steady > 0 ? best.Delimiter : ',';
        }

        private static int CountOutsideQuotes(string line, char delimiter)
        {
            int count = 0;
            bool quoted = false, fieldStart = true;
            foreach (char c in line)
            {
                // A quote opens a field only at its start, so 5" in the middle is plain text.
                if (c == '"' && (quoted || fieldStart)) quoted = !quoted;
                else if (c == delimiter && !quoted) count++;
                fieldStart = c == delimiter;
            }
            return count;
        }

        private static RawSheet ReadExcel(MemoryStream file, string? sheetName)
        {
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true))
            {
                if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
                    throw new SheetException("This workbook holds too much data. Please upload a smaller one.");
            }

            file.Position = 0;
            using var workbook = new XLWorkbook(file);
            var sheets = workbook.Worksheets.Where(s => s.Visibility == XLWorksheetVisibility.Visible).ToList();
            var names = sheets.Select(s => s.Name).ToList();

            var sheet = sheets.FirstOrDefault(s => s.Name == sheetName)
                ?? sheets.FirstOrDefault(s => s.RangeUsed() != null);

            // RangeUsed() gives the smallest block that actually contains data.
            var range = sheet?.RangeUsed();
            if (sheet == null || range == null)
                return new RawSheet(names, sheet?.Name ?? "", [], 0);

            int columns = range.ColumnCount();
            CheckSize((long)range.RowCount() * columns);

            var rows = new List<SheetRow>();
            foreach (var row in range.Rows())
            {
                var cells = new string[columns];
                var numbers = new double?[columns];
                for (int c = 0; c < columns; c++)
                    (cells[c], numbers[c]) = ReadCell(row.Cell(c + 1));

                int number = row.RangeAddress.FirstAddress.RowNumber;
                rows.Add(new SheetRow { Number = number, Cells = cells, Numbers = numbers, Hidden = sheet.Row(number).IsHidden });
            }

            return new RawSheet(names, sheet.Name, rows, FilterHeader(sheet, rows) ?? FindHeader(rows));
        }

        private static (string Text, double? Number) ReadCell(IXLCell cell)
        {
            // Formulas: use the result Excel saved. Only calculate when there isn't one.
            var value = cell.HasFormula ? cell.CachedValue : cell.Value;
            if (cell.HasFormula && value.IsBlank)
            {
                try { value = cell.Value; }
                catch (Exception) { return ("", null); } // a function this library can't calculate
            }

            if (value.IsNumber)
            {
                double number = value.GetNumber();

                // Excel stores 5% as 0.05. Read it as 5%, the same as in a CSV file.
                var format = cell.Style.NumberFormat;
                if (format.NumberFormatId is 9 or 10 || format.Format.Contains('%'))
                {
                    // 15 digits, because 0.07 x 100 would otherwise give 7.000000000000001.
                    var percent = (number * 100).ToString("G15", CultureInfo.InvariantCulture);
                    return (percent + "%", double.Parse(percent, CultureInfo.InvariantCulture));
                }
                return (number.ToString(CultureInfo.InvariantCulture), number);
            }
            if (value.IsDateTime)
            {
                // Year first, so dates look the same on every computer and sort correctly.
                var date = value.GetDateTime();
                return (date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), null);
            }
            return (value.ToString(CultureInfo.InvariantCulture).Trim(), null);
        }

        private static void CheckSize(long cells)
        {
            if (cells > MaxCells)
                throw new SheetException($"This file has too many cells. The limit is {MaxCells.ToString("N0", CultureInfo.InvariantCulture)} (rows × columns).");
        }

        // ---- Finding the table ----

        // Filter buttons or an Excel table mark the header row for certain.
        private static int? FilterHeader(IXLWorksheet sheet, List<SheetRow> rows)
        {
            int? number = sheet.AutoFilter.IsEnabled ? sheet.AutoFilter.Range?.RangeAddress.FirstAddress.RowNumber
                : sheet.Tables.FirstOrDefault(t => t.ShowHeaderRow)?.RangeAddress.FirstAddress.RowNumber;
            int index = rows.FindIndex(r => r.Number == number);
            return index >= 0 && rows[index].Filled >= 2 ? index : null;
        }

        /// <summary>
        /// Titles and notes fill only a few cells, so the header is the first row that is
        /// about as full as the table itself.
        /// </summary>
        public static int FindHeader(List<SheetRow> rows)
        {
            int first = rows.FindIndex(r => r.Filled > 0);
            if (first < 0) return 0;

            var search = rows.Skip(first).Take(HeaderSearchRows).ToList();
            double needed = search.Max(r => r.Filled) * 0.6;
            int offset = search.FindIndex(r => r.Filled >= needed);
            if (offset == 0) return first;

            // Further down, a row of mostly numbers is data, so there is no header to find.
            var candidate = search[offset];
            int numeric = candidate.Cells.Count(c => c != "" && char.IsDigit(c.TrimStart('-', '(', '+').FirstOrDefault()));
            return numeric * 2 >= candidate.Filled ? first : first + offset;
        }

        public static CleanTable Clean(RawSheet raw, int? headerRowNumber, bool skipTotals)
        {
            var notes = new List<string>();

            int headerIndex = raw.Rows.FindIndex(r => r.Number == headerRowNumber);
            if (headerIndex < 0) headerIndex = raw.HeaderIndex;
            var header = raw.Rows[headerIndex];

            if (raw.SheetNames.Count > 1)
                notes.Add($"Only the sheet \"{raw.SheetName}\" was read.");
            if (raw.Rows.Take(headerIndex).Any(r => r.Filled > 0))
                notes.Add($"Column names come from row {header.Number}. Everything above it was skipped.");

            var below = raw.Rows.Skip(headerIndex + 1).ToList();
            var rows = below.Where(r => r.Filled > 0).ToList();

            // Spacer columns have neither a name nor data.
            var columns = Enumerable.Range(0, header.Cells.Length)
                .Where(c => header.Cells[c] != "" || rows.Any(r => r.Cell(c) != ""))
                .ToArray();

            // Rows below the table's last record don't count as skipped.
            int lastFilled = below.FindLastIndex(r => r.Filled > 0);
            int blank = below.Take(lastFilled + 1).Count(r => r.Filled == 0);
            if (blank > 0)
                notes.Add($"{blank} blank {(blank == 1 ? "row was" : "rows were")} left out.");

            rows = rows.Select(r => new SheetRow
            {
                Number = r.Number,
                Cells = columns.Select(r.Cell).ToArray(),
                Numbers = columns.Select(r.ExcelNumber).ToArray(),
                Hidden = r.Hidden
            }).Where(r => r.Filled > 0).ToList();

            if (skipTotals)
            {
                var totals = FindTotals(rows, columns.Length);
                if (totals.Count > 0)
                {
                    rows = rows.Where(r => !totals.Contains(r.Number)).ToList();
                    var listed = string.Join(", ", totals.Order().Take(8)) + (totals.Count > 8 ? "…" : "");
                    notes.Add(totals.Count == 1
                        ? $"Row {listed} was left out because it looks like a total."
                        : $"{totals.Count} rows were left out because they look like totals (rows {listed}).");
                }
            }

            int hidden = rows.Count(r => r.Hidden);
            if (hidden > 0)
                notes.Add($"{hidden} {(hidden == 1 ? "row is" : "rows are")} hidden in Excel, for example by a filter, but still included here.");

            return new CleanTable(columns.Select(c => header.Cells[c]).ToArray(), rows, notes);
        }

        /// <summary>
        /// Finds total rows by their label ("Total", "Jumlah"), or, when they have no label,
        /// because their numbers equal the sum of the rows above.
        /// </summary>
        private static HashSet<int> FindTotals(List<SheetRow> rows, int columns)
        {
            var totals = new HashSet<int>();
            if (rows.Count < 2) return totals;

            var styles = Enumerable.Range(0, columns)
                .Select(c =>
                {
                    var text = rows.Where(r => r.ExcelNumber(c) == null && r.Cell(c) != "").Select(r => r.Cell(c)).ToList();
                    var style = NumberFormatDetector.Detect(text);
                    return style == DecimalStyle.Unknown ? NumberFormatDetector.AssumeThousands(text) : style;
                }).ToArray();

            double? Number(SheetRow r, int c) => r.ExcelNumber(c)
                ?? (NumberFormatDetector.TryParse(r.Cell(c), styles[c], out var n) ? n : null);

            // Records usually fill more cells than totals do. This protects a customer called "Total Energi".
            var fills = rows.Select(r => r.Filled).Order().ToList();
            double typical = fills[fills.Count / 2];

            var all = new double[columns];
            var sinceLast = new double[columns];
            int records = 0;

            foreach (var row in rows)
            {
                var numbers = Enumerable.Range(0, columns).Select(c => (Col: c, Value: Number(row, c)))
                    .Where(x => x.Value.HasValue).Select(x => (x.Col, Value: x.Value!.Value)).ToList();
                bool hasText = numbers.Count < row.Cells.Count(c => c != "" && !NumberFormatDetector.IsPlaceholder(c));

                bool labelled = row.Cells.Any(c => TotalOnly.IsMatch(c))
                    || (row.Filled < typical && row.Cells.Any(c => TotalLabel.IsMatch(c)));
                bool sums(double[] running) => numbers.All(x => Math.Abs(x.Value - running[x.Col]) < 0.01);
                bool unlabelled = !hasText && numbers.Count > 0 && records >= 2 && row.Filled < typical
                    && numbers.Any(x => x.Value != 0) && (sums(all) || sums(sinceLast));

                if (labelled || unlabelled)
                {
                    totals.Add(row.Number);
                    Array.Clear(sinceLast);
                    continue;
                }

                records++;
                foreach (var (col, value) in numbers) { all[col] += value; sinceLast[col] += value; }
            }

            return totals;
        }
    }
}
