using DotNetEnv;

using GammonX.Engine.Analysis;

using GammonX.Mars.NN.Analysis;
using GammonX.Mars.NN.Services;

using GammonX.Hosting;

using GammonX.Mars.Server;

using GammonX.Models.Enums;

using Microsoft.Extensions.Options;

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
// GAME SERVICE SETUP
// -------------------------------------------------------------------------------
builder.Services.Configure<ServiceOptions>(
    builder.Configuration.GetSection("SERVICE"));
// -------------------------------------------------------------------------------
// DEPENDENCY INJECTION
// -------------------------------------------------------------------------------
builder.Services.AddKeyedSingleton<IFeatureEvalService, PlakotoFeatureEvalService>(GameModus.Plakoto);
builder.Services.AddKeyedSingleton<IFeatureEvalService, FevgaFeatureEvalService>(GameModus.Fevga);
builder.Services.AddKeyedSingleton<IFeatureEvalService, DefaultFeatureEvalService>(GameModus.Backgammon, (serviceProvider, _) => new DefaultFeatureEvalService(serviceProvider, GameModus.Backgammon));
builder.Services.AddKeyedSingleton<IFeatureEvalService, DefaultFeatureEvalService>(GameModus.Tavla, (serviceProvider, _) => new DefaultFeatureEvalService(serviceProvider, GameModus.Tavla));
builder.Services.AddKeyedSingleton<IFeatureEvalService, DefaultFeatureEvalService>(GameModus.Portes, (serviceProvider, _) => new DefaultFeatureEvalService(serviceProvider, GameModus.Portes));
builder.Services.AddKeyedSingleton<IFeatureVectorExtractor, PlakotoFeatureVectorExtractor>(GameModus.Plakoto);
builder.Services.AddKeyedSingleton<IFeatureVectorExtractor, FevgaFeatureVectorExtractor>(GameModus.Fevga);
builder.Services.AddKeyedSingleton<IFeatureVectorExtractor, DefaultFeatureVectorExtractor>(GameModus.Backgammon);
builder.Services.AddKeyedSingleton<IFeatureVectorExtractor, DefaultFeatureVectorExtractor>(GameModus.Tavla);
builder.Services.AddKeyedSingleton<IFeatureVectorExtractor, DefaultFeatureVectorExtractor>(GameModus.Portes);
// -------------------------------------------------------------------------------
// GAME ANALYSIS SETUP
// Analyses take a slot of the AnalysisLimiter (ANALYSIS__MAX_CONCURRENT_GAMES); bot endpoints never do.
// -------------------------------------------------------------------------------
builder.Services.Configure<AnalysisServiceOptions>(builder.Configuration.GetSection("ANALYSIS"));
builder.Services.AddSingleton<AnalysisLimiter>();
builder.Services.AddSingleton<IMatchReplayService, MatchReplayService>();
builder.Services.AddSingleton(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<IOptions<AnalysisServiceOptions>>().Value;
    var netNames = new Dictionary<GameModus, string>();
    foreach (var modus in new[] { GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Plakoto, GameModus.Fevga })
    {
        // the net name becomes part of the analysis version, so a promoted net invalidates cached analyses
        var netName = (serviceProvider.GetKeyedService<INeuralEvalService>(modus) as BatchedNeuralEvalService)?.Metadata.Name;
        netNames[modus] = netName ?? "linear";
    }

    var analysisOptions = new AnalysisOptions
    {
        ReferenceDepth = options.SEARCH_DEPTH,
        MaxDegreeOfParallelism = options.MAX_DEGREE_OF_PARALLELISM,
        TopCandidateCount = options.TOP_CANDIDATE_COUNT,
        NetNames = netNames,
    };
    return new GameAnalyzer(modus => serviceProvider.GetRequiredKeyedService<IFeatureEvalService>(modus), analysisOptions);
});
// The max batch size of a forward pass; see docs/performance-eval-batching.md for its evaluation
const int maxInferenceBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize;
// -------------------------------------------------------------------------------
// NEURAL EVAL SERVICE SETUP
// ONNX Runtime configuration
// - maxBatchSize: the maximum number of positions to process in a single batch
// - OMP_NUM_THREADS: intra-op threads (defaults to 1)
// - MKL_NUM_THREADS: overrides OMP_NUM_THREADS when set
// Every session runs its operators sequentially, so there are no inter-op threads.
// Thread settings are read once before loading any models; changes require a restart.
// -------------------------------------------------------------------------------
var inferenceOptions = InferenceRuntime.Initialize();

GameModus[] neuralModi = [GameModus.Plakoto, GameModus.Fevga, GameModus.Backgammon, GameModus.Tavla, GameModus.Portes];
foreach (var modus in neuralModi)
{
    // a missing model keeps the linear evaluation for this modus
    var inference = EmbeddedNeuralNets.Load(typeof(Program).Assembly, modus, inferenceOptions, maxInferenceBatchSize);
    if (inference == null)
    {
        continue;
    }

    builder.Services.AddKeyedSingleton<INeuralEvalService>(modus, (_, _) => inference);
    builder.Services.AddSingleton<IHostedService>(inference);
}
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
// CORS SETUP
// -------------------------------------------------------------------------------
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .AllowAnyOrigin()
            .AllowAnyMethod()
            .AllowAnyHeader();
    });
});
// -------------------------------------------------------------------------------
// CORE SETUP
// -------------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddHealthChecks();
var app = builder.Build();

app.Logger.LogInformation(
    "Mars inference configured with ONNX Runtime, {IntraOpThreads} intra-op thread(s) and sequential execution.",
    inferenceOptions.IntraOpThreads);

// -------------------------------------------------------------------------------
// ROUTING SETUP
// -------------------------------------------------------------------------------
var basePath = app.Services.GetRequiredService<IOptions<ServiceOptions>>().Value.BasePath;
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
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapControllers();
app.Run();
