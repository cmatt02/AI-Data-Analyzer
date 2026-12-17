using System.Net;
using System.Text;
using System.Text.Json;
using AI_Data_Analyzer.Controllers;
using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>What the AI is told, and how its answers and errors are handled.</summary>
    public class InsightsTests
    {
        // Three full months and a December that stops on the 10th.
        private static DatasetDetailsViewModel Sales() => Csv(
            "Tanggal;Kota;Harga Satuan;Penjualan;Diskon",
            "01/09/2026;Jakarta;50;1.000;5%",
            "30/09/2026;Bandung;70;1.000;0%",
            "10/10/2026;Jakarta;50;3.000;10%",
            "28/11/2026;Jakarta;90;1.500;0%",
            "10/12/2026;Bandung;60;500;5%");

        private static string Prompt(DatasetDetailsViewModel result) => InsightsPrompt.Build(Request(result));

        private static InsightsRequest Request(DatasetDetailsViewModel result) => new()
        {
            FileName = "sales.csv",
            RowCount = result.RowCount,
            ColumnCount = result.ColumnCount,
            NumericColumns = result.NumericColumns,
            TextColumns = result.TextColumns,
            UnreadablePerColumn = result.UnreadablePerColumn,
            NumericStats = result.NumericStats,
            TextStats = result.InsightTextStats,
            DateStats = result.DateStats,
            Breakdowns = result.Breakdowns,
            SampleRows = result.InsightRows
        };

        private static string Line(string prompt, string start) =>
            prompt.Split('\n').First(l => l.Trim().StartsWith($"- \"{start}\"")
                && l.Contains("rows"));

        [Fact]
        public void AI_gets_totals_and_shares_per_category()
        {
            var jakarta = Line(Prompt(Sales()), "Jakarta");

            Assert.Contains("rows 3", jakarta);
            Assert.Contains("\"Penjualan\" total 5,500", jakarta);
            Assert.Contains("78.6% of all \"Penjualan\"", jakarta); // 5,500 of 7,000
        }

        [Fact]
        public void AI_gets_totals_and_changes_per_month()
        {
            var prompt = Prompt(Sales());

            Assert.Contains("\"Penjualan\" total 3,000", Line(prompt, "Oct 2026"));
            Assert.Contains("up 50% from the month before", Line(prompt, "Oct 2026")); // from 2,000
            Assert.Contains("down 50% from the month before", Line(prompt, "Nov 2026"));
        }

        [Fact]
        public void Half_a_month_is_never_reported_as_a_drop()
        {
            var december = Line(Prompt(Sales()), "Dec 2026");

            Assert.Contains("INCOMPLETE", december);
            Assert.DoesNotContain("down", december);
        }

        [Fact]
        public void Unit_prices_and_percentages_are_averaged_but_not_added_up()
        {
            var jakarta = Line(Prompt(Sales()), "Jakarta");

            Assert.Contains("\"Harga Satuan\" average 63.333", jakarta);
            Assert.DoesNotContain("\"Harga Satuan\" total", jakarta);
            Assert.Contains("\"Diskon\" average 5%", jakarta);
            Assert.DoesNotContain("\"Diskon\" total", jakarta);
        }

        [Fact]
        public void Phone_numbers_emails_and_ids_are_never_sent()
        {
            var result = Csv("Nama;Telepon;Kontak;Email;NIK;Harga",
                "Ani;0812-0000-1000;081200001000;ani@contoh.id;3600000000000001;10",
                "Budi;0812-0000-1111;081200001111;budi@contoh.id;3600000000000002;20",
                "Ani;0812-0000-1000;081200001000;ani@contoh.id;3600000000000001;35");
            var request = Request(result);
            var sent = JsonSerializer.Serialize(request) + InsightsPrompt.Build(request);

            Assert.DoesNotContain("0812", sent);
            Assert.DoesNotContain("@contoh.id", sent);
            Assert.DoesNotContain("36000", sent);
            Assert.Contains("Ani", sent); // other columns are sent, as the privacy page says
            Assert.Equal("0812-0000-1000", result.PreviewRows[1][1]); // the page still shows them
        }

        [Fact]
        public void Sales_in_a_column_called_Phone_are_still_sent()
        {
            var result = Csv("Kota;Phone", "A;150.000.000", "B;250.000.000", "A;1.500.000");

            Assert.Contains("\"150.000.000\"", Prompt(result));
        }

        [Fact]
        public void AI_is_told_which_group_wins_for_each_measure()
        {
            // Motor sells the most in total, but Trafo has the highest average.
            var prompt = Prompt(Csv("Kategori;Penjualan", "Motor;400", "Motor;500", "Motor;600", "Trafo;700", "Trafo;650"));

            Assert.Contains("Highest \"Penjualan\" total: \"Motor\" (1,500). Lowest: \"Trafo\" (1,350).", prompt);
            Assert.Contains("Highest \"Penjualan\" average: \"Trafo\" (675). Lowest: \"Motor\" (500).", prompt);
        }

        [Fact]
        public void An_incomplete_month_is_never_named_the_lowest()
        {
            // December has the lowest total (500), but the file stops on the 10th.
            Assert.Contains("Highest \"Penjualan\" total: \"Oct 2026\" (3,000). Lowest: \"Nov 2026\" (1,500).", Prompt(Sales()));
        }

        [Fact]
        public void AI_is_told_what_the_outliers_are()
        {
            var result = Csv("Kota;Harga;Qty", "A;10;1", "B;11;3", "A;12;2", "B;13;5", "A;14;4", "B;500;6");

            Assert.Contains("outliers 1 of 6 values (value 500)", Prompt(result));
            Assert.Contains("outliers 0", Prompt(result));
        }

        [Fact]
        public void AI_is_told_about_values_that_could_not_be_read()
        {
            var result = Csv("Tanggal;Harga", "16/12/2026;10", "17/12/2026;20", "18/12/2026;30", "19/12/2026;40", "menyusul;60");
            var prompt = Prompt(result);

            Assert.Equal(1, result.UnreadablePerColumn["Tanggal"]);
            Assert.Contains("couldn't be read", prompt);
        }

        [Fact]
        public void Many_categories_are_cut_to_the_highest_ones()
        {
            var rows = Enumerable.Range(1, 20).SelectMany(i => new[] { $"Toko {i};{i}00", $"Toko {i};{i}00" });
            var result = Csv(rows.Prepend("Toko;Penjualan").ToArray());
            var stores = result.Breakdowns.First(b => b.By == "Toko");

            Assert.Equal(8, stores.Groups.Count);
            Assert.Equal(12, stores.NotShown);
            Assert.Equal("Toko 20", stores.Groups[0].Name);
        }

        [Fact]
        public void Demo_mode_names_the_best_month_and_never_calls_the_AI()
        {
            var ai = new FakeAi(HttpStatusCode.OK, "{}");
            var (status, text) = Generate(ai, Request(Sales()), demoMode: true);

            Assert.Equal(200, status);
            Assert.Contains("`Oct 2026` is the highest month", text);
            Assert.Contains("No AI was used", text);
            Assert.Equal(0, ai.Calls);
        }

        [Fact]
        public void Sends_the_summary_and_returns_the_answer()
        {
            var ai = new FakeAi(HttpStatusCode.OK, """{"content":[{"type":"text","text":"Sales peaked in October."}]}""");
            var (status, text) = Generate(ai, Request(Sales()));

            Assert.Equal(200, status);
            Assert.StartsWith("Sales peaked in October.", text);
            Assert.Contains("Written by AI", text); // readers should know to check it
            Assert.Equal("test-key", ai.Key);
            Assert.Contains("Oct 2026", ai.Body);
        }

        [Theory]
        [InlineData(401, "key is wrong or has expired")]
        [InlineData(404, "Anthropic:Model")]
        [InlineData(429, "wait a minute")]
        [InlineData(529, "overloaded")]
        public void Explains_errors_from_the_AI_service(int code, string expected)
        {
            var (status, text) = Generate(new FakeAi((HttpStatusCode)code, "{}"), Request(Sales()));

            Assert.True(status >= 400);
            Assert.Contains(expected, text);
        }

        [Fact]
        public void Says_when_there_is_no_key()
        {
            var ai = new FakeAi(HttpStatusCode.OK, "{}");
            var (status, text) = Generate(ai, Request(Sales()), key: "");

            Assert.Equal(503, status);
            Assert.Contains("no Anthropic API key", text);
            Assert.Equal(0, ai.Calls);
        }

        private static (int Status, string Text) Generate(FakeAi ai, InsightsRequest request, bool demoMode = false, string key = "test-key")
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Insights:DemoMode"] = demoMode.ToString(),
                ["Anthropic:ApiKey"] = key
            }).Build();
            var controller = new InsightsController(config, ai, NullLogger<InsightsController>.Instance);

            var result = controller.Generate(request).GetAwaiter().GetResult();
            var (status, value) = result switch
            {
                JsonResult json => (200, json.Value),
                ObjectResult other => (other.StatusCode ?? 200, other.Value),
                _ => throw new InvalidOperationException($"Unexpected result: {result}")
            };
            using var body = JsonDocument.Parse(JsonSerializer.Serialize(value));
            return (status, body.RootElement.GetProperty(status == 200 ? "insights" : "error").GetString()!);
        }

        /// <summary>Stands in for the Anthropic API, so the tests are free and work offline.</summary>
        private sealed class FakeAi(HttpStatusCode status, string answer) : HttpMessageHandler, IHttpClientFactory
        {
            public int Calls { get; private set; }
            public string Key { get; private set; } = "";
            public string Body { get; private set; } = "";

            public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Calls++;
                Key = request.Headers.GetValues("x-api-key").Single();
                Body = await request.Content!.ReadAsStringAsync(cancel);
                return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
            }
        }
    }
}
