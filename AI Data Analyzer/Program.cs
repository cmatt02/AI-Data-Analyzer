using AI_Data_Analyzer.Services;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddHttpClient();
builder.Services.AddRateLimiter(options => RequestLimits.Configure(options, builder.Configuration));

var app = builder.Build();

// Behind a hosting service, every request seems to come from its proxy, so all visitors would
// share one rate limit. This reads the visitor's real address from the proxy instead. Only the
// last addresses in the header are trusted, because visitors can make up the earlier ones.
// Keep it at 0 when there is no proxy.
int proxyCount = app.Configuration.GetValue("Hosting:ProxyCount", 0);
if (proxyCount > 0)
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = proxyCount
    };
    // Hosts change their proxy addresses, so count them instead of listing them.
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseRateLimiter();

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
