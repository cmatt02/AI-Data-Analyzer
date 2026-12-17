using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>Reading dates, and totals per day, month and year.</summary>
    public class DateTests
    {
        [Theory]
        [InlineData("16/12/2026")]
        [InlineData("16-12-2026")]
        [InlineData("16.12.2026")]
        [InlineData("16/12/26")]
        [InlineData("2026-12-16")]
        [InlineData("16/12/2026 14:30")]
        [InlineData("2026-12-16T14:30:00")]
        [InlineData("16 Desember 2026")]
        [InlineData("16 Des 2026")]
        [InlineData("16-Dec-26")]
        [InlineData("Rabu, 16 Desember 2026")]
        [InlineData("December 16, 2026")]
        public void Reads_many_ways_of_writing_a_date(string text)
        {
            Assert.True(DateDetector.TryParse(text, DayOrder.DayFirst, out var date, out var hasDay));
            Assert.Equal(new DateTime(2026, 12, 16), date);
            Assert.True(hasDay);
        }

        [Theory]
        [InlineData("31/02/2026")] // there is no 31 February
        [InlineData("2026")]
        [InlineData("1.500.000")]
        [InlineData("0812-0000-1000")]
        [InlineData("Blok A, 12")]
        [InlineData("Tipe 2026")]
        [InlineData("14:30")]
        public void Refuses_text_that_is_not_a_date(string text) =>
            Assert.False(DateDetector.TryParse(text, DayOrder.DayFirst, out _, out _));

        [Fact]
        public void Adds_up_per_month_in_order_of_time()
        {
            var result = Csv("Tanggal;Harga", "16/12/2025;400", "05/11/2025;100", "20/11/2025;50", "02/01/2026;300");

            var months = result.Timelines["Tanggal"]["Month"];
            Assert.Equal(new[] { "Nov 2025", "Dec 2025", "Jan 2026" }, months.Names);
            Assert.Equal(new double?[] { 150, 400, 300 }, months.Sums["Harga"]);
            Assert.Equal(new[] { 2, 1, 1 }, months.Rows);

            var years = result.Timelines["Tanggal"]["Year"];
            Assert.Equal(new double?[] { 550, 300 }, years.Sums["Harga"]);
        }

        [Fact]
        public void A_month_without_rows_is_kept_as_a_gap()
        {
            var months = Csv("Tanggal;Harga", "15/01/2026;100", "16/03/2026;200").Timelines["Tanggal"]["Month"];

            Assert.Equal(new[] { "Jan 2026", "Feb 2026", "Mar 2026" }, months.Names);
            Assert.Equal(new[] { 1, 0, 1 }, months.Rows);
        }

        [Fact]
        public void Date_column_is_neither_text_nor_number()
        {
            var result = Csv("Tanggal;Harga", "16/12/2026;100", "17/12/2026;200");

            Assert.Equal(new[] { "Tanggal" }, result.DateColumns);
            Assert.DoesNotContain("Tanggal", result.TextColumns);
            Assert.DoesNotContain("Tanggal", result.NumericColumns);
            Assert.Equal(new DateColumnStats("Tanggal", 2, "16 Dec 2026", "17 Dec 2026", 2), result.DateStats[0]);
        }

        [Fact]
        public void One_clear_date_settles_the_unclear_ones()
        {
            // 03/04 could be 3 April or 4 March, until 12/16 shows that the month comes first.
            var result = Csv("Date;Price", "03/04/2026;100", "12/16/2026;200");

            Assert.Equal("4 Mar 2026", result.DateStats[0].First);
            result.AssertNote("03/04/2026 is read as 4 Mar 2026.");
        }

        [Fact]
        public void Another_column_can_settle_the_order()
        {
            var result = Csv("Order;Paid;Price", "03/04/2026;04/16/2026;100", "05/04/2026;05/20/2026;200");

            Assert.Equal("4 Mar 2026", result.DateStats[0].First);
        }

        [Fact]
        public void Unclear_dates_are_read_day_first_and_shown_as_a_guess()
        {
            var result = Csv("Tanggal;Harga", "03/04/2026;100", "05/06/2026;200");

            Assert.Equal("3 Apr 2026", result.DateStats[0].First);
            result.AssertNote("This is a guess");
        }

        [Fact]
        public void Missing_and_unreadable_dates_are_left_out_and_noted()
        {
            var result = Csv("Tanggal;Harga", "16/12/2026;10", "17/12/2026;20", "18/12/2026;30", "19/12/2026;40", "20/12/2026;50", "menyusul;60", "-;70");

            Assert.Equal(5, result.DateStats[0].Count);
            Assert.Equal(1, result.MissingValuesPerColumn["Tanggal"]);
            result.AssertNote("couldn't be read as a date");
            AssertNumber(150, result.Timelines["Tanggal"]["Month"].Sums["Harga"][0]);
        }

        [Fact]
        public void Whole_months_have_no_day_chart()
        {
            var result = Csv("Bulan;Harga", "Oktober 2026;100", "November 2026;200", "Desember 2026;300");

            Assert.Equal("Oct 2026", result.DateStats[0].First);
            Assert.False(result.Timelines["Bulan"].ContainsKey("Day"));
            Assert.Equal(3, result.Timelines["Bulan"]["Month"].Names.Count);
        }

        [Fact]
        public void Long_periods_do_not_give_hundreds_of_bars()
        {
            var periods = Csv("Tanggal;Harga", "16/12/1950;100", "17/12/2026;200").Timelines["Tanggal"];

            Assert.Equal(new[] { "Year" }, periods.Keys);
            Assert.Equal(77, periods["Year"].Names.Count);
        }

        [Fact]
        public void Excel_dates_work_the_same()
        {
            var result = Excel(sheet =>
            {
                sheet.Cell("A1").Value = "Tanggal"; sheet.Cell("B1").Value = "Harga";
                sheet.Cell("A2").Value = new DateTime(2026, 4, 3); sheet.Cell("B2").Value = 100;
                sheet.Cell("A3").Value = new DateTime(2026, 5, 6); sheet.Cell("B3").Value = 200;
            });

            Assert.Equal("3 Apr 2026", result.DateStats[0].First);
            Assert.DoesNotContain(result.ReadingNotes, note => note.Contains("guess")); // Excel dates are never unclear
        }

        [Fact]
        public void AI_is_told_which_dates_the_file_covers()
        {
            var result = Csv("Tanggal;Harga", "16/12/2026;100", "17/12/2026;200");
            var prompt = InsightsPrompt.Build(new InsightsRequest { DateStats = result.DateStats });

            Assert.Contains("from \"16 Dec 2026\" to \"17 Dec 2026\"", prompt);
        }
    }
}
