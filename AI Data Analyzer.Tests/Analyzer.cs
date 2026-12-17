using System.Text;
using AI_Data_Analyzer.Controllers;
using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace AI_Data_Analyzer.Tests
{
    /// <summary>
    /// Sends a small file through the same upload action the website uses, so each test
    /// checks what a person would really see.
    /// </summary>
    internal static class Analyzer
    {
        /// <summary>Uploads CSV text, one argument per line, and returns the results page data.</summary>
        public static DatasetDetailsViewModel Csv(params string[] lines) =>
            Accepted(Upload(CsvBytes(lines), "test.csv"));

        /// <summary>Uploads a CSV that should be refused, and returns the message shown.</summary>
        public static string CsvError(params string[] lines) =>
            Refused(Upload(CsvBytes(lines), "test.csv"));

        /// <summary>Uploads a workbook with one sheet, filled in by the test.</summary>
        public static DatasetDetailsViewModel Excel(Action<IXLWorksheet> fill)
        {
            using var workbook = new XLWorkbook();
            fill(workbook.AddWorksheet("Data"));
            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return Accepted(Upload(stream.ToArray(), "test.xlsx"));
        }

        /// <summary>Uploads any bytes under any name, for files that should be refused.</summary>
        public static string FileError(byte[] content, string fileName) => Refused(Upload(content, fileName));

        /// <summary>The statistics of one numeric column. Fails when the column isn't numeric.</summary>
        public static NumericColumnStats Stats(this DatasetDetailsViewModel result, string column) =>
            Assert.Single(result.NumericStats, s => s.Column == column);

        /// <summary>Checks that a column was read as text and has no sum or mean.</summary>
        public static void AssertText(this DatasetDetailsViewModel result, string column)
        {
            Assert.Contains(column, result.TextColumns);
            Assert.DoesNotContain(result.NumericStats, s => s.Column == column);
        }

        /// <summary>Checks that one of the notes under "How this file was read" contains the text.</summary>
        public static void AssertNote(this DatasetDetailsViewModel result, string text) =>
            Assert.Contains(result.ReadingNotes, note => note.Contains(text));

        /// <summary>Compares numbers, allowing for tiny rounding differences.</summary>
        public static void AssertNumber(double expected, double? actual)
        {
            Assert.NotNull(actual);
            Assert.True(Math.Abs(expected - actual.Value) < 0.0001, $"Expected {expected}, but got {actual}.");
        }

        private static byte[] CsvBytes(string[] lines) => Encoding.UTF8.GetBytes(string.Join("\r\n", lines));

        private static (IActionResult Result, DatasetsController Controller) Upload(byte[] content, string fileName)
        {
            var context = new DefaultHttpContext();
            var controller = new DatasetsController
            {
                ControllerContext = new ControllerContext { HttpContext = context },
                TempData = new TempDataDictionary(context, new NoTempData())
            };
            var file = new FormFile(new MemoryStream(content), 0, content.Length, "file", fileName);
            var result = controller.Upload(file, sheet: null, headerRow: null).GetAwaiter().GetResult();
            return (result, controller);
        }

        private static DatasetDetailsViewModel Accepted((IActionResult Result, DatasetsController Controller) upload)
        {
            var errors = Errors(upload.Controller);
            Assert.True(errors == "", $"The file was refused: {errors}");
            var model = Assert.IsType<ViewResult>(upload.Result).Model;
            return Assert.IsType<DatasetDetailsViewModel>(model);
        }

        private static string Refused((IActionResult Result, DatasetsController Controller) upload)
        {
            var errors = Errors(upload.Controller);
            Assert.True(errors != "", "The file was accepted, but it should have been refused.");
            return errors;
        }

        private static string Errors(DatasetsController controller) =>
            string.Join(" ", controller.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));

        // The controller stores its error popup here. Tests don't need it to be kept.
        private sealed class NoTempData : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }
    }
}
