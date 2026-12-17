using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>Deciding which columns are numbers, and which values are missing.</summary>
    public class ColumnTests
    {
        [Fact]
        public void Rupiah_column_is_numeric()
        {
            var harga = Csv("Kota;Harga", "A;Rp 1.500.000", "B;Rp 2.750.000", "A;Rp 3.000.000", "B;Rp 4.000.000").Stats("Harga");

            Assert.Equal(4, harga.Count);
            AssertNumber(11250000, harga.Sum);
            AssertNumber(2812500, harga.Mean);
        }

        [Theory]
        [InlineData("-")]
        [InlineData("Rp -")]
        [InlineData("N/A")]
        [InlineData("#N/A")]
        [InlineData("")]
        public void Placeholder_counts_as_missing_not_zero(string cell)
        {
            var result = Csv("Kota;Harga", "A;1.500.000", "B;2.750.000", "A;" + cell, "B;4.000.000");

            Assert.Equal(1, result.TotalMissingValues);
            Assert.Equal(3, result.Stats("Harga").Count);
            AssertNumber(2750000, result.Stats("Harga").Mean); // a zero would pull this down
        }

        [Fact]
        public void One_unreadable_value_does_not_cost_the_column_its_statistics()
        {
            var result = Csv("Kota;Harga", "A;1.500.000", "B;2.750.000", "A;3.000.000", "B;4.000.000", "C;5.000.000", "C;belum ada");

            AssertNumber(16250000, result.Stats("Harga").Sum);
            result.AssertNote("belum ada");
        }

        [Fact]
        public void Column_with_too_few_numbers_is_text_and_says_why()
        {
            var result = Csv("Kota;Harga", "A;1.500", "B;2.750", "A;3.000", "B;x", "C;y");

            result.AssertText("Harga");
            result.AssertNote("only 3 of its 5 values are numbers");
        }

        [Fact]
        public void Different_currencies_are_never_added_together()
        {
            var result = Csv("Kota;Harga", "A;Rp 1.500", "B;$ 20", "A;Rp 3.000");

            result.AssertText("Harga");
            result.AssertNote("mixes units");
        }

        [Fact]
        public void Percentages_have_a_mean_but_no_sum()
        {
            var margin = Csv("Kota;Margin", "A;12,5%", "B;0", "A;7%").Stats("Margin");

            AssertNumber(6.5, margin.Mean);
            Assert.Null(margin.Sum);
        }

        [Fact]
        public void Percentages_mixed_with_plain_numbers_stay_text()
        {
            // 12% and 0,15 can't be compared without knowing what 0,15 means.
            var result = Csv("Kota;Margin", "A;12%", "B;0,15", "A;7%");

            result.AssertText("Margin");
            result.AssertNote("mixes percentages with plain numbers");
        }

        [Fact]
        public void Phone_numbers_are_not_added_up()
        {
            Csv("Nama;Kontak;Harga", "Ani;081200001000;10", "Budi;081200001111;20", "Cici;081200001222;35").AssertText("Kontak");
            Csv("Nama;Kontak;Harga", "Ani;+6281200001000;10", "Budi;+6281200001111;20", "Cici;+6281200001222;35").AssertText("Kontak");
        }

        [Fact]
        public void Codes_with_leading_zeros_are_text() =>
            Csv("Pelanggan;Harga", "00012;10", "00049;20", "00086;35").AssertText("Pelanggan");

        [Fact]
        public void Sales_in_a_column_called_Phone_are_still_numbers()
        {
            // Here "Phone" is a product. The thousands separators show these are amounts.
            var result = Csv("Kota;Phone;Laptop", "A;150.000.000;200.000.000", "B;250.000.000;300.000.000", "A;1.500.000;5.000.000");

            AssertNumber(401500000, result.Stats("Phone").Sum);
        }

        [Fact]
        public void Years_are_used_for_grouping()
        {
            var result = Csv("Tahun;Harga", "2024;100", "2025;200", "2024;300", "2025;50", "2025;10");

            result.AssertText("Tahun");
            var perYear = result.Categories["Tahun"];
            AssertNumber(400, perYear.Sums["Harga"][perYear.Names.IndexOf("2024")]);
            AssertNumber(260, perYear.Sums["Harga"][perYear.Names.IndexOf("2025")]);
        }

        [Fact]
        public void Row_numbers_are_left_out_of_the_statistics()
        {
            var result = Csv("No;Harga", "1;500", "2;700", "3;600");

            Assert.DoesNotContain(result.NumericStats, s => s.Column == "No");
            AssertNumber(1800, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Empty_side_of_a_journal_row_is_not_missing()
        {
            var result = Csv("Akun;Debit;Kredit", "Kas;Rp 1.500.000;-", "Jual;-;Rp 1.500.000", "Kas;250.000;-", "Jual;-;250.000");

            Assert.Equal(0, result.TotalMissingValues);
            AssertNumber(1750000, result.Stats("Debit").Sum);
            AssertNumber(1750000, result.Stats("Kredit").Sum);
        }

        [Fact]
        public void Preview_shows_cells_as_written()
        {
            var result = Csv("Kota;Harga", "A;Rp 1.500.000", "B;-", "A;Rp 3.000.000");

            Assert.Equal("Rp 1.500.000", result.PreviewRows[1][1]);
            Assert.Equal("-", result.PreviewRows[2][1]);
        }
    }
}
