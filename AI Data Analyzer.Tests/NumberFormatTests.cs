using AI_Data_Analyzer.Services;
using static AI_Data_Analyzer.Tests.Analyzer;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>Reading numbers written as text, in Indonesian and English style.</summary>
    public class NumberFormatTests
    {
        [Theory]
        [InlineData("1.500.000", 1500000.0)]
        [InlineData("1.234,5", 1234.5)]
        [InlineData("Rp 1.500.000", 1500000.0)]
        [InlineData("Rp. 1.500.000,00", 1500000.0)]
        [InlineData("Rp1.500.000,-", 1500000.0)] // the dash means "no cents", not a minus
        [InlineData("1.500.000 IDR", 1500000.0)]
        [InlineData("-Rp 1.500.000", -1500000.0)]
        [InlineData("Rp -1.500.000", -1500000.0)]
        [InlineData("(Rp 1.500.000)", -1500000.0)]
        [InlineData("500-", -500.0)]
        [InlineData("12,5%", 12.5)]
        public void Reads_indonesian_numbers(string text, double expected)
        {
            Assert.True(NumberFormatDetector.TryParse(text, DecimalStyle.Comma, out var number));
            AssertNumber(expected, number);
        }

        [Theory]
        [InlineData("1,500,000", 1500000.0)]
        [InlineData("$1,234.50", 1234.5)]
        [InlineData("USD 20", 20.0)]
        public void Reads_english_numbers(string text, double expected)
        {
            Assert.True(NumberFormatDetector.TryParse(text, DecimalStyle.Dot, out var number));
            AssertNumber(expected, number);
        }

        [Theory]
        [InlineData("")]
        [InlineData("-")]
        [InlineData("--5")]
        [InlineData("A12")]
        [InlineData("Rp")]
        [InlineData("Rpm 5")]
        [InlineData("16/12/2026")]
        public void Refuses_text_that_is_not_a_number(string text) =>
            Assert.False(NumberFormatDetector.TryParse(text, DecimalStyle.Comma, out _));

        [Fact]
        public void A_clear_column_settles_an_unclear_one()
        {
            // 1.500 alone could be 1500 or 1.5. The comma in Berat shows this file uses decimal commas.
            var result = Csv("Berat;Harga", "12,5;1.500", "8,75;2.750");

            AssertNumber(4250, result.Stats("Harga").Sum);
            AssertNumber(21.25, result.Stats("Berat").Sum);
        }

        [Fact]
        public void A_guess_is_shown_as_a_guess()
        {
            var result = Csv("Kota;Harga", "A;1.500", "B;2.750");

            AssertNumber(4250, result.Stats("Harga").Sum);
            result.AssertNote("This is a guess");
        }

        [Fact]
        public void Mixed_decimal_styles_stay_text()
        {
            var result = Csv("Kota;Harga", "A;1.234,5", "B;1,234.5", "A;2.000,5");

            result.AssertText("Harga");
            result.AssertNote("mixes decimal commas and decimal dots");
        }
    }
}
