# AI Data Analyzer

Upload a CSV or Excel file and get statistics, charts, a written summary and a PDF report. Built for real business files, including the Indonesian number formats that many tools misread.

![Sales per month, with the list of how the file was read](docs/screenshot.png)

## What it does

- **Reads messy files.** It finds the table below title rows, detects the CSV separator and leaves out total rows such as "Total" or "Jumlah".
- **Understands Indonesian numbers.** `Rp 1.500.000,-`, `1.234,5` and `(Rp 500)` are read correctly, and `-` or `N/A` counts as missing.
- **Reads dates.** `16/12/2026`, `16 Des 2026` and `2026-12-16` all work. It checks whether the day or the month comes first.
- **Knows what not to add up.** Phone numbers, codes, years and IDs are kept out of the totals.
- **Calculates from every row.** Sum, mean, median, standard deviation, outliers and missing values.
- **Draws charts.** Totals or averages per day, month, year or category, plus histograms and line charts.
- **Writes insights.** Claude explains the calculated totals per category and period, and never has to do the math. Months that the file covers only partly are marked, so they aren't reported as a drop. A demo mode works without an API key.
- **Creates reports.** Download a PDF or print the results.

Every guess is shown. A panel called "How this file was read" lists what was skipped, converted or left out.

## Privacy

- Uploaded files are processed in memory and never written to disk or a database.
- The AI never receives the full file. When you ask for insights, it gets the file name, column names, statistics (including the most common text values), totals for the main categories and periods, and the first five rows.
- Columns named like a phone number, email address or ID number are left out of what the AI gets.
- In demo mode, nothing is sent to an AI service.

## Tech stack

| Part | Technology |
|---|---|
| Web app | ASP.NET Core MVC on .NET 10, C# |
| Excel files | ClosedXML |
| Page | Razor, Bootstrap, Chart.js |
| AI insights | Anthropic API (Claude), called from the server |
| Reports | jsPDF, created in the browser |
| Tests | xUnit |

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/cmatt02/AI-Data-Analyzer.git
cd "AI-Data-Analyzer/AI Data Analyzer"
dotnet run
```

Then open http://localhost:5144. The app starts in demo mode, so no API key is needed.

### Use real AI insights

Store your key outside the code, then turn demo mode off:

```bash
dotnet user-secrets set "Anthropic:ApiKey" "your-key"
dotnet user-secrets set "Insights:DemoMode" "false"
```

To use another model, set `Anthropic:Model` the same way. Request limits are under `Limits` in `appsettings.json`.

## Put it online

- On a hosting service, set `Hosting__ProxyCount` to the number of proxies in front of the app (usually `1`). Otherwise all visitors share one rate limit.
- Keep demo mode on for a public site, or set a spending limit for your Anthropic key first. The app's own daily limit resets when it restarts.

## Run the tests

From the repository folder:

```bash
dotnet test "AI Data Analyzer.slnx"
```

The tests send small CSV and Excel files through the real upload action, and compare the statistics with values calculated by hand.

## How it works

1. `SheetReader` reads the file and finds the table inside it.
2. `NumberFormatDetector` works out how each column writes its numbers.
3. `DateDetector` does the same for dates.
4. `DatasetStatistics` calculates the statistics and chart data from every row.
5. `InsightsBreakdowns` picks the most useful totals per category and period.
6. `InsightsPrompt` sends those results to Claude, so the AI explains numbers instead of calculating them.

## Limits

- Files up to 10 MB and 2 million cells
- One table per sheet, with a single header row

## Next

- [ ] Live demo
- [ ] Ask questions about your data
