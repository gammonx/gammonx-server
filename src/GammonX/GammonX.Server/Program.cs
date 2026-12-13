using DotNetEnv;

using GammonX.Engine.Services;

using GammonX.Hosting;

using GammonX.Models.Helpers;

using GammonX.Server;
using GammonX.Server.Bot;
using GammonX.Server.Controllers;
using GammonX.Diagnostics.Server;
using GammonX.Server.Extensions;
using GammonX.Server.Queue;
using GammonX.Server.Services;

using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;

using Serilog;

// -------------------------------------------------------------------------------
// ENVIRONMENT SETUP
// -------------------------------------------------------------------------------
var isDocker = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
if (!isDocker)
{
    var envLocal = Path.Combine(Directory.GetCurrentDirectory(), ".env.local");
    var env = Path.Combine(Directory.GetCurrentDirectory(), ".env");

    if (File.Exists(envLocal))
    {
        Env.Load(envLocal);
    }
    else if (File.Exists(env))
    {
        Env.Load(env);
    }
}
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
// -------------------------------------------------------------------------------
// LOGGING SETUP
// -------------------------------------------------------------------------------
builder.Host.UseSerilog((context, _, configuration) =>
{
    configuration
        .ApplyLogLevels(context.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console();
});
// -------------------------------------------------------------------------------
// GAME SERVICE SETUP
// -------------------------------------------------------------------------------
builder.Services.Configure<GameServiceOptions>(
    builder.Configuration.GetSection("GAME_SERVICE"));
// -------------------------------------------------------------------------------
// WORK QUEUE SETUP
// -------------------------------------------------------------------------------
builder.Services.AddWorkQueueServices(builder.Configuration.GetSection("WORK_QUEUE"));
// -------------------------------------------------------------------------------
// API GATEWAY SETUP
// -------------------------------------------------------------------------------
builder.Services.AddRepositoryServices(builder.Configuration.GetSection("REPOSITORY"));
// -------------------------------------------------------------------------------
// DEPENDENCY INJECTION
// -------------------------------------------------------------------------------
// development allows plain HTTP and unsigned cache requests to non-loopback hosts such as LocalStack in docker compose
var isDevelopment = builder.Environment.IsDevelopment();
builder.Services.AddMatchmakingServices(builder.Configuration, allowHttp: isDevelopment, requireSignedRequests: !isDevelopment);
builder.Services.AddHostedService<RankedMatchmakingWorker>();
builder.Services.AddHostedService<NormalMatchmakingWorker>();
builder.Services.AddHostedService<BotMatchmakingWorker>();
builder.Services.AddSingleton<LobbyCleanupService>();
builder.Services.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>();
builder.Services.AddSingleton<IMatchSessionFactory, MatchSessionFactory>();
builder.Services.AddSingleton<IGameSessionFactory, GameSessionFactory>();
builder.Services.AddSingleton<IDiceServiceFactory, DiceServiceFactory>();
builder.Services.AddSingleton<ICancellationTokenService, LocalCancelTokenService>();
builder.Services.AddSingleton<MatchEventDelivery>();
builder.Services.AddSingleton<IMatchEventDelivery>(services => services.GetRequiredService<MatchEventDelivery>());
builder.Services.AddSingleton<IDeadlineEventDelivery>(services => services.GetRequiredService<MatchEventDelivery>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MatchLifecycleService>();
builder.Services.AddHostedService(services => services.GetRequiredService<MatchLifecycleService>());
builder.Services.AddSingleton<BotTurnRecoveryService>();
builder.Services.AddHostedService(services => services.GetRequiredService<BotTurnRecoveryService>());
// -------------------------------------------------------------------------------
// BOT SERVICE SETUP
// -------------------------------------------------------------------------------
builder.Services.Configure<BotServiceOptions>(
    builder.Configuration.GetSection("BOT_SERVICE"));

var botServiceOptions = builder.Configuration.GetSection("BOT_SERVICE").Get<BotServiceOptions>();
if (botServiceOptions != null && !string.IsNullOrEmpty(botServiceOptions.WILDBG))
{
    builder.Services.AddHttpClient(WellKnownBotServices.WildBg, (sp, client) =>
    {
        var options = sp.GetRequiredService<IOptions<BotServiceOptions>>().Value;
        client.BaseAddress = new Uri(options.WILDBG);
        client.Timeout = TimeSpan.FromSeconds(options.TIMEOUT_SECONDS);
    });
    builder.Services.AddKeyedSingleton<IBotService>(WellKnownBotServices.WildBg, (sp, _) =>
    new WildbgBotService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(WellKnownBotServices.WildBg)));
}
if (botServiceOptions != null && !string.IsNullOrEmpty(botServiceOptions.MARS))
{
    builder.Services.AddSingleton(sp =>
    {
        var options = sp.GetRequiredService<IOptions<BotServiceOptions>>().Value;
        return new MarsClient(options.MAX_RETRY_ATTEMPTS, options.RETRY_BASE_DELAY_MILLISECONDS)
        {
            BaseAddress = new Uri(options.MARS),
            Timeout = TimeSpan.FromSeconds(options.TIMEOUT_SECONDS),
        };
    });
    builder.Services.AddKeyedSingleton<IBotService>(WellKnownBotServices.Mars, (sp, _) =>
        new MarsBotService(sp.GetRequiredService<MarsClient>()));
}
// -------------------------------------------------------------------------------
// MATCH ANALYSIS SETUP
// -------------------------------------------------------------------------------
builder.Services.AddAnalysisServices(builder.Configuration);
// -------------------------------------------------------------------------------
// AUTHENTICATION + AUTHORIZATION SETUP
// -------------------------------------------------------------------------------
builder.Services.AddAuthenticationConfig();
// -------------------------------------------------------------------------------
// CORS SETUP
// -------------------------------------------------------------------------------
if (isDevelopment)
{
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
        .WithOrigins("http://localhost:8081", "http://127.0.0.1:8081")
        .WithMethods("GET", "POST")
        .WithHeaders("Content-Type", "Authorization")
        .WithExposedHeaders("Retry-After")));
}
// -------------------------------------------------------------------------------
// CORE SETUP
// -------------------------------------------------------------------------------
// we trust X-Forwarded-* headers from CloudFront/ALB so Request. Scheme reflects the original https scheme.
// without this, UseHttpsRedirection can issue 307s that break the SignalR WebSocket upgrade.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Hub and controller usage keeps the polling background workers running. Health checks deliberately do not.
builder.Services.AddControllers(options => options.Filters.Add<WorkerActivityActionFilter>());
builder.Services.AddSignalR(options =>
    {
        options.AddFilter<MetricsHubFilter>();
        options.AddFilter<WorkerActivityHubFilter>();
    })
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
    });
// Preserve the configured JSON contract while observing the actual serialization pass.
builder.Services.Replace(ServiceDescriptor.Singleton<IHubProtocol, MetricsJsonHubProtocol>());

builder.Services.AddHostedService(services =>
{
    var matches = services.GetRequiredService<IMatchSessionRepository>();
    var timers = services.GetRequiredService<ICancellationTokenService>();
    var matchmaking = services.GetRequiredService<IMatchmakingService>();
    return new ServerStateMetrics(() => matches.Count, () => timers.Count, () => matchmaking.LobbyCount);
});
// we add a health check for the game server itself
builder.Services.AddHealthChecks()
// we add a health check for the mars bot service
    .AddCheck<MarsHealthCheck>("mars-bot")
// we also add a third health check for the SQS work queues
    .AddCheck<WorkQueueHealthCheck>("sqs-work-queues");

var app = builder.Build();

// we validate bot service URLs eagerly so a missing env var surfaces at startup rather than mid-game when the first bot move is requested.
var botOptions = app.Services.GetRequiredService<IOptions<BotServiceOptions>>().Value;
if (string.IsNullOrEmpty(botOptions.WILDBG))
    Log.Warning("BOT_SERVICE__WILDBG is not configured");
if (string.IsNullOrEmpty(botOptions.MARS))
    throw new InvalidOperationException("BOT_SERVICE__MARS is not configured. Set the environment variable before starting the server.");
// -------------------------------------------------------------------------------
// ROUTING SETUP
// -------------------------------------------------------------------------------

// we must run before any middleware that inspects scheme/host (HTTPS redirect, auth, redirect URI generation).
app.UseForwardedHeaders();

var basePath = app.Services.GetRequiredService<IOptions<GameServiceOptions>>().Value.BasePath;
app.UsePathBase(basePath);
app.Use((context, next) =>
{
    context.Request.PathBase = basePath;
    return next();
});
// -------------------------------------------------------------------------------
// APP CONFIGURATION
// -------------------------------------------------------------------------------
app.UseHttpsRedirection();
if (app.Environment.IsDevelopment())
{
    // Expo Web sends an OPTIONS preflight before JSON requests, without a player token.
    app.UseCors();
}
app.UseAuthentication();
app.UseAuthorization();
app.MapHub<MatchLobbyHub>("/matchhub");
app.MapHealthChecks("/health");
app.MapControllers();

Log.Information("SERILOG LOGLEVEL: {SerilogLogLevel}", Environment.GetEnvironmentVariable("LOG_LEVEL__DEFAULT"));
Log.Information("ASPNETCORE LOGLEVEL: {AspNetCoreLogLevel}", Environment.GetEnvironmentVariable("LOG_LEVEL__MICROSOFTASPNETCORE"));
Log.Information("WILDBG BOT SERVICE URL: {BotServiceUrl}", Environment.GetEnvironmentVariable("BOT_SERVICE__WILDBG"));
Log.Information("MARS BOT SERVICE URL: {BotServiceUrl}", Environment.GetEnvironmentVariable("BOT_SERVICE__MARS"));
Log.Information("BOT SERVICE TIMEOUT: {BotServiceTimeout}s", Environment.GetEnvironmentVariable("BOT_SERVICE__TIMEOUT_SECONDS"));
Log.Information("BOT SERVICE ANALYSIS TIMEOUT: {AnalysisTimeout}s", botOptions.ANALYSIS_TIMEOUT_SECONDS);
Log.Information("GAME SERVICE BASEPATH: {GameServiceBasePath}", Environment.GetEnvironmentVariable("GAME_SERVICE__BASEPATH"));

app.Run();
