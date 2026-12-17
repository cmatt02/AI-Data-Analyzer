using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>Finding the table in a CSV file: separators, titles, totals and broken files.</summary>
    public class CsvLayoutTests
    {
        [Theory]
        [InlineData(",")]
        [InlineData(";")]
        [InlineData("\t")]
        [InlineData("|")]
        public void Finds_the_separator(string separator)
        {
            string Line(params string[] cells) => string.Join(separator, cells);
            var result = Csv(Line("Kota", "Harga"), Line("A", "1500"), Line("B", "2500"));

            Assert.Equal(new[] { "Kota", "Harga" }, result.Headers);
            AssertNumber(4000, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Comma_in_the_title_does_not_decide_the_separator()
        {
            var result = Csv("Laporan Penjualan, Desember 2026", "Kota;Harga;Qty", "A;1.500.000;2", "B;2.750.000;3", "A;3.000.000;4");

            Assert.Equal(new[] { "Kota", "Harga", "Qty" }, result.Headers);
            AssertNumber(7250000, result.Stats("Harga").Sum);
            result.AssertNote("Column names come from row 2");
        }

        [Fact]
        public void Decimal_commas_do_not_decide_the_separator()
        {
            var result = Csv("a;b", "1,5;2,5", "3,5;2,7", "4,5;8,5");

            Assert.Equal(new[] { "a", "b" }, result.Headers);
            AssertNumber(9.5, result.Stats("a").Sum);
        }

        [Fact]
        public void Separators_inside_quotes_are_part_of_the_text()
        {
            var result = Csv("Kota,Harga,Catatan", "A,1500,\"x, y; z\"", "B,2500,ok", "A,3500,\"a, b\"");

            Assert.Equal(3, result.ColumnCount);
            Assert.Equal("x, y; z", result.PreviewRows[1][2]);
        }

        [Fact]
        public void Inch_mark_inside_a_cell_is_fine()
        {
            var result = Csv("Barang,Harga", "Pipa 2\",1500", "Kabel,2500", "Pipa 5\",700");

            Assert.Equal("Pipa 2\"", result.PreviewRows[1][0]);
            AssertNumber(4700, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Misplaced_quote_names_the_line()
        {
            var error = CsvError("Barang,Harga", "Pipa 2,1500", "\"Pipa 3\" besar\",2500", "Kabel,3500");

            Assert.Contains("Line 3", error);
            Assert.Contains("Pipa 3", error);
        }

        [Fact]
        public void Labelled_total_row_is_left_out()
        {
            var result = Csv("Kota;Harga", "A;1.500.000", "B;2.750.000", "Total;4.250.000");

            Assert.Equal(2, result.RowCount);
            AssertNumber(4250000, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Unlabelled_total_row_with_a_dash_is_left_out()
        {
            var result = Csv("Kota;Harga;Qty;Ket", "A;1.500.000;2;x", "B;2.750.000;3;y", "C;3.000.000;4;z", ";7.250.000;-;");

            Assert.Equal(3, result.RowCount);
            AssertNumber(7250000, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Customer_called_Total_is_kept()
        {
            var result = Csv("Nama;Harga", "Total Energi;100", "Maju;200", "Jaya;350");

            Assert.Equal(3, result.RowCount);
        }

        [Fact]
        public void Repeated_column_names_are_told_apart()
        {
            var result = Csv("Kota;Total;Total", "A;10;20", "B;30;50");

            Assert.Equal(new[] { "Kota", "Total", "Total (2)" }, result.Headers);
        }

        [Fact]
        public void Wrong_files_are_refused_with_a_reason()
        {
            Assert.Contains("select a CSV or Excel file", FileError([], "empty.csv"));
            Assert.Contains(".csv or .xlsx", FileError([1, 2, 3], "photo.png"));
            Assert.Contains("Could not parse", FileError([1, 2, 3], "broken.xlsx"));
            Assert.Contains("too large", FileError(new byte[10 * 1024 * 1024 + 1], "big.csv"));
        }

        [Fact]
        public void Mostly_empty_sheet_is_refused() =>
            Assert.Contains("cells in this file are empty", CsvError("a;b;c;d;e;f", "1;;;;;", ";2;;;;", ";;3;;;"));
    }
}
