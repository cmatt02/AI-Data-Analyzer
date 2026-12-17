using ClosedXML.Excel;
using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>Excel files, where numbers are stored separately from how they look.</summary>
    public class ExcelTests
    {
        private static void AddRow(IXLWorksheet sheet, int row, params XLCellValue[] cells)
        {
            for (int i = 0; i < cells.Length; i++) sheet.Cell(row, i + 1).Value = cells[i];
        }

        [Fact]
        public void Real_numbers_are_never_reread_from_text()
        {
            // 1.234 stored as a number is 1.234. As text it could be mistaken for 1234.
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Kota", "Berat");
                AddRow(sheet, 2, "A", 1.234);
                AddRow(sheet, 3, "B", 2.5);
            });

            AssertNumber(3.734, result.Stats("Berat").Sum);
        }

        [Theory]
        [InlineData("0%")]
        [InlineData("0.00%")]
        [InlineData("0.0%")]
        public void Percent_cells_match_the_same_values_in_a_csv(string format)
        {
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Kota", "Diskon");
                AddRow(sheet, 2, "A", 0.05);
                AddRow(sheet, 3, "B", 0.07);
                AddRow(sheet, 4, "A", 0.12);
                sheet.Range("B2:B4").Style.NumberFormat.Format = format;
            });

            AssertNumber(8, result.Stats("Diskon").Mean);
            Assert.Null(result.Stats("Diskon").Sum);
            Assert.Equal("7%", result.PreviewRows[2][1]);
        }

        [Fact]
        public void Numbers_typed_as_text_and_dashes_are_handled()
        {
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Kota", "Harga");
                AddRow(sheet, 2, "A", 1500.5);
                AddRow(sheet, 3, "B", "-");
                AddRow(sheet, 4, "A", "Rp 2.500");
                AddRow(sheet, 5, "B", 3000);
                AddRow(sheet, 6, "Total", 7000.5);
            });

            Assert.Equal(4, result.RowCount);
            Assert.Equal(1, result.TotalMissingValues);
            AssertNumber(7000.5, result.Stats("Harga").Sum);
        }

        [Fact]
        public void Phone_numbers_are_recognized_without_their_leading_zero()
        {
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Nama", "Telepon", "Motor HP");
                AddRow(sheet, 2, "Ani", 81200001000, 5);
                AddRow(sheet, 3, "Budi", 81200001111, 7.5);
                AddRow(sheet, 4, "Cici", 81200001222, 10);
            });

            result.AssertText("Telepon");
            AssertNumber(22.5, result.Stats("Motor HP").Sum); // horsepower, not a handphone
        }

        [Fact]
        public void Title_rows_above_the_table_are_skipped()
        {
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Laporan Penjualan");
                AddRow(sheet, 3, "Kota", "Harga", "Qty");
                AddRow(sheet, 4, "A", 1500, 2);
                AddRow(sheet, 5, "B", 2500, 3);
            });

            Assert.Equal(new[] { "Kota", "Harga", "Qty" }, result.Headers);
            Assert.Equal(2, result.RowCount);
        }

        [Fact]
        public void Dates_are_written_year_first()
        {
            var result = Excel(sheet =>
            {
                AddRow(sheet, 1, "Tanggal", "Harga");
                AddRow(sheet, 2, new DateTime(2026, 12, 16), 1500);
                AddRow(sheet, 3, new DateTime(2026, 12, 17), 2500);
            });

            Assert.Equal("2026-12-16", result.PreviewRows[1][0]);
        }
    }
}
