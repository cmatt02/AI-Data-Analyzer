using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;

namespace AI_Data_Analyzer.Services
{
    /// <summary>
    /// Limits that stop one visitor from overloading the app or using up the AI credit.
    /// Change the numbers under "Limits" in appsettings.json.
    /// </summary>
    public static class RequestLimits
    {
        public static void Configure(RateLimiterOptions options, IConfiguration config)
        {
            int insightsPerMinute = config.GetValue("Limits:InsightsPerMinutePerVisitor", 5);
            int insightsPerDay = config.GetValue("Limits:InsightsPerDayTotal", 100);
            int uploadsPerMinute = config.GetValue("Limits:UploadsPerMinutePerVisitor", 20);
            bool demoMode = config.GetValue("Insights:DemoMode", false);

            // The visitor limit comes first, so requests it refuses don't use up the daily total.
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(context => ActionOf(context) switch
                {
                    "Insights.Generate" => Window("insights:" + Visitor(context), insightsPerMinute, TimeSpan.FromMinutes(1)),
                    "Datasets.Upload" => Window("upload:" + Visitor(context), uploadsPerMinute, TimeSpan.FromMinutes(1)),
                    // Checking a file before upload. Changing sheets checks it again, so allow more.
                    "Datasets.Inspect" => Window("inspect:" + Visitor(context), uploadsPerMinute * 2, TimeSpan.FromMinutes(1)),
                    _ => RateLimitPartition.GetNoLimiter("none")
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    ActionOf(context) == "Insights.Generate" && !demoMode
                        ? Window("insights:all", insightsPerDay, TimeSpan.FromDays(1))
                        : RateLimitPartition.GetNoLimiter("none")));

            options.OnRejected = async (rejected, cancel) =>
            {
                var response = rejected.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;

                bool longWait = false;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                {
                    response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
                    longWait = wait > TimeSpan.FromMinutes(1);
                }

                if (ActionOf(rejected.HttpContext) == "Insights.Generate")
                    await response.WriteAsJsonAsync(new
                    {
                        error = longWait
                            ? "AI insights have reached today's limit. Please come back tomorrow."
                            : "You've asked for several insights in a short time. Please wait a minute and try again."
                    }, cancel);
                else
                    await response.WriteAsync("Too many uploads in a short time. Please wait a minute, then go back and try again.", cancel);
            };
        }

        // Only POST requests count; opening the upload page is free.
        private static string ActionOf(HttpContext context)
        {
            var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            return action != null && HttpMethods.IsPost(context.Request.Method)
                ? $"{action.ControllerName}.{action.ActionName}"
                : "";
        }

        private static string Visitor(HttpContext context) =>
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        private static RateLimitPartition<string> Window(string key, int limit, TimeSpan window) =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limit,
                Window = window,
                QueueLimit = 0
            });
    }
}
