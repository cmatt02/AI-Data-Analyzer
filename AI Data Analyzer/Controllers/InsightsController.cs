using System.Text;
using System.Text.Json;
using AI_Data_Analyzer.Models;
using AI_Data_Analyzer.Services;
using Microsoft.AspNetCore.Mvc;

namespace AI_Data_Analyzer.Controllers
{
    public class InsightsController : Controller
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<InsightsController> _logger;

        public InsightsController(IConfiguration config, IHttpClientFactory httpClientFactory,
            ILogger<InsightsController> logger)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(1024 * 1024)] // summaries only, so 1 MB is plenty
        public async Task<IActionResult> Generate([FromBody] InsightsRequest? req)
        {
            if (req == null || !ModelState.IsValid)
                return Error(400, "The dataset summary could not be read. Please upload the file again.");

            // Demo mode never contacts the AI service, so it costs nothing.
            if (_config.GetValue("Insights:DemoMode", false))
                return Json(new { insights = DemoInsights.Build(req) });

            var apiKey = _config["Anthropic:ApiKey"];
            if (string.IsNullOrWhiteSpace(apiKey))
                return Error(503, "AI insights aren't set up yet: the server has no Anthropic API key.");

            // Model is configurable; default to a fast, low-cost model.
            var model = _config["Anthropic:Model"] ?? "claude-haiku-4-5-20251001";

            var payload = new
            {
                model,
                max_tokens = 1200,
                messages = new[]
                {
                    new { role = "user", content = InsightsPrompt.Build(req) }
                }
            };

            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(60);

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            httpReq.Headers.Add("x-api-key", apiKey);
            httpReq.Headers.Add("anthropic-version", "2023-06-01");
            httpReq.Content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            try
            {
                using var resp = await client.SendAsync(httpReq);
                var body = await resp.Content.ReadAsStringAsync();

                if (!resp.IsSuccessStatusCode)
                {
                    var (status, message) = ExplainError((int)resp.StatusCode, body);
                    _logger.LogWarning("Anthropic API returned {Status}: {Body}", (int)resp.StatusCode,
                        body.Length > 500 ? body[..500] : body);
                    return Error(status, message);
                }

                // Response: { "content": [ { "type": "text", "text": "..." }, ... ] }
                using var doc = JsonDocument.Parse(body);
                var sb = new StringBuilder();
                if (doc.RootElement.TryGetProperty("content", out var content))
                {
                    foreach (var block in content.EnumerateArray())
                    {
                        if (block.TryGetProperty("type", out var t) && t.GetString() == "text"
                            && block.TryGetProperty("text", out var txt))
                        {
                            sb.Append(txt.GetString());
                        }
                    }
                }

                var text = sb.ToString().Trim();
                if (string.IsNullOrEmpty(text))
                    return Error(502, "The AI returned an empty answer. Please try again.");

                // Added here, so the page, the PDF and the printed report all show it.
                return Json(new { insights = text + "\n\n" + AiNote });
            }
            catch (TaskCanceledException)
            {
                return Error(504, "The AI took too long to answer. Please try again.");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Could not reach the Anthropic API");
                return Error(502, "The server could not reach the AI service. Please try again in a moment.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Generating insights failed");
                return Error(500, "Something went wrong while generating insights.");
            }
        }

        private const string AiNote = "*Written by AI. Check important numbers against the tables.*";

        private ObjectResult Error(int status, string message) => StatusCode(status, new { error = message });

        /// <summary>
        /// Turns an Anthropic API error into a message that says whether retrying can help.
        /// Error types: https://platform.claude.com/docs/en/api/errors
        /// </summary>
        private static (int Status, string Message) ExplainError(int status, string body)
        {
            string type = "", detail = "", code = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    type = Text(error, "type");
                    detail = Text(error, "message");
                    if (error.TryGetProperty("details", out var details))
                        code = Text(details, "error_code");
                }
            }
            catch (JsonException)
            {
                // Not JSON, for example an error page from a proxy. The status code still helps.
            }

            bool Mentions(string phrase) => detail.Contains(phrase, StringComparison.OrdinalIgnoreCase);

            // Low credit and self-set spend limits can arrive as a general 400, so the text is checked too.
            if (status == 402 || type == "billing_error" || Mentions("credit balance"))
                return (503, "AI insights are unavailable because the AI account is out of credit. Trying again won't help until credit is added.");
            if (code == "enforced_spend_limit_reached" || Mentions("usage limits"))
                return (503, "AI insights are unavailable because the AI account has reached its spending limit. Trying again won't help until the limit resets or is raised.");

            return status switch
            {
                401 => (503, "AI insights are unavailable because the server's Anthropic API key is wrong or has expired."),
                403 => (503, "AI insights are unavailable because the server's Anthropic API key doesn't have permission to use this model."),
                404 => (503, "AI insights are unavailable because the AI model in the server settings no longer exists. Check Anthropic:Model."),
                429 => (429, "The AI service is receiving too many requests. Please wait a minute and try again."),
                529 => (503, "The AI service is overloaded right now. Please try again in a few minutes."),
                504 => (504, "The AI took too long to answer. Please try again."),
                >= 500 => (502, "The AI service is having a problem. Please try again in a few minutes."),
                _ => (502, "The AI service could not process this dataset.")
            };
        }

        private static string Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()! : "";
    }
}
