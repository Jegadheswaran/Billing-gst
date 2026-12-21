using System.Net;
using System.Threading.RateLimiting;
using Invoxify.OtpService;
using Invoxify.OtpService.Email;
using Microsoft.AspNetCore.HttpOverrides;

// The Invoxify email verification service: a small HTTPS API between the desktop programs and the email provider.
// It holds the provider key and the receipt signing key; the desktop programs hold neither.

if (args is ["generate-secrets"])
{
    ReceiptSigner.PrintNewSecrets();
    return;
}

var builder = WebApplication.CreateBuilder(args);
var settings = ServiceSettings.From(builder.Configuration, builder.Environment);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 8 * 1024; // every request is a few hundred bytes
});
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new Store(settings.DatabasePath));
builder.Services.AddSingleton(new Keyed(settings.Pepper));
builder.Services.AddSingleton(new ReceiptSigner(settings.ReceiptPrivateKey));
builder.Services.AddSingleton<OtpEngine>();
builder.Services.AddHostedService<Housekeeping>();
if (settings.Provider == "Brevo")
    builder.Services.AddHttpClient<IEmailProvider, BrevoEmailProvider>(http => http.Timeout = TimeSpan.FromSeconds(15));
else
    builder.Services.AddSingleton<IEmailProvider, DevelopmentDropProvider>();

// Behind a reverse proxy (Caddy, nginx, a platform's load balancer): trust its forwarded address and scheme, and only its.
builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
{
    forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    forwarded.ForwardLimit = 1;
    foreach (var proxy in settings.KnownProxies) forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
    if (settings.BehindPlatformProxy)
    {
        // A hosting platform (such as Render) whose own proxy is the only way in: its forwarded address and scheme are trusted.
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
    }
});

// A first, coarse limit per IP address. The finer limits (per email, installation and challenge) are in OtpEngine.
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = settings.Limits.RequestsPerIpPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var app = builder.Build();
app.UseForwardedHeaders();
if (settings.RequireHttps)
{
    app.Use(async (http, next) =>
    {
        if (http.Request.IsHttps || http.Request.Path.StartsWithSegments("/healthz")) { await next(); return; }
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        await http.Response.WriteAsJsonAsync(new { error = "https_required", message = "Use HTTPS." });
    });
}
app.UseRateLimiter();

static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
static IResult SignInAgain() => OtpEngine.Problem(401, "unauthorized", "This installation is not recognised. It will register again.");

var api = app.MapGroup("/v1");
api.MapPost("/installations", (HttpContext http, OtpEngine engine) => engine.Register(Ip(http)));
api.MapPost("/challenges", async (HttpContext http, ChallengeRequest body, OtpEngine engine, CancellationToken cancel) =>
    engine.Authenticate(http) is { } who ? await engine.RequestAsync(who, body, Ip(http), cancel) : SignInAgain());
api.MapPost("/challenges/{id}/resend", async (HttpContext http, string id, OtpEngine engine, CancellationToken cancel) =>
    engine.Authenticate(http) is { } who ? await engine.ResendAsync(who, id, Ip(http), cancel) : SignInAgain());
api.MapPost("/challenges/{id}/verify", (HttpContext http, string id, VerifyRequest body, OtpEngine engine) =>
    engine.Authenticate(http) is { } who ? engine.Verify(who, id, body) : SignInAgain());
api.MapPost("/notices", async (HttpContext http, NoticeRequest body, OtpEngine engine, CancellationToken cancel) =>
    engine.Authenticate(http) is { } who ? await engine.NoticeAsync(who, body, cancel) : SignInAgain());
app.MapGet("/healthz", (Store store) => store.Healthy() ? Results.Json(new { status = "ok" }) : Results.StatusCode(503));

app.Run();

/// <summary>Every ten minutes: erases finished challenges' addresses and code hashes, and old counters.</summary>
internal sealed class Housekeeping(OtpEngine engine, ILogger<Housekeeping> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try { engine.Clean(); }
            catch (Microsoft.Data.Sqlite.SqliteException problem) { log.LogWarning("Housekeeping failed: {Code}", problem.SqliteErrorCode); }
        } while (await timer.WaitForNextTickAsync(stopping));
    }
}
