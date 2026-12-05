using System.Diagnostics;
using System.Net.Http.Json;

using Amazon.Runtime;

using GammonX.Engine.Services;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Extensions;
using GammonX.Server.Repository;
using GammonX.Server.Services;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Server.Tests.Extensions;

public sealed class MatchmakingConfigurationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("LOCAL", false)]
    [InlineData("DISTRIBUTED", true)]
    public void ResolvesSelectedProviderForAllConsumers(string? selection, bool distributed)
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IGameSessionFactory, GameSessionFactory>();
        services.AddSingleton<IMatchSessionFactory, MatchSessionFactory>();
        services.AddSingleton<IDiceServiceFactory, DiceServiceFactory>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>();
        services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>();
        services.AddSingleton<ICancellationTokenService, LocalCancelTokenService>();
        var endpoint = distributed ? "http://127.0.0.1/" : null;

        // Act
        services.AddMatchmakingServices(Config(selection, endpoint), allowHttp: false, requireSignedRequests: true);
        using var provider = services.BuildServiceProvider();

        // Assert
        foreach (var mode in new[] { MatchModus.Normal, MatchModus.Ranked, MatchModus.Bot })
        {
            Assert.Equal(distributed, provider.GetRequiredKeyedService<IMatchmakingService>(mode) is DistMatchmakingService);
        }
        Assert.Equal(distributed, provider.GetRequiredService<IMatchmakingService>() is DistMatchmakingService);
        Assert.Equal(distributed, provider.GetRequiredService<IMatchSessionRepository>() is DistMatchSessionRepository);
        Assert.Equal(distributed, provider.GetRequiredService<ITurnDeadlineRegistration>() is DistTurnDeadlineRegistration);
        if (distributed)
        {
            Assert.IsType<LobbyClient>(provider.GetRequiredKeyedService<IDistCacheClient>(typeof(LobbyCommands)));
            Assert.IsType<MatchSessionClient>(provider.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands)));
        }
    }

    [Theory]
    [InlineData("other", null)]
    [InlineData("", null)]
    [InlineData("DISTRIBUTED", null)]
    [InlineData("DISTRIBUTED", "http://gateway.example")]
    public void RejectsInvalidSelectionBeforeStartingWorkers(string mode, string? endpoint)
    {
        // Arrange
        var configuration = Config(mode, endpoint);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMatchmakingServices(configuration, allowHttp: false, requireSignedRequests: false));
    }

    [Theory]
    [InlineData("http://aws-stack-local:4566/restapis/gammonx/dev/_user_request_/", true, true)]
    [InlineData("http://aws-stack-local:4566/restapis/gammonx/dev/_user_request_/", false, false)]
    [InlineData("https://gateway.example/dev/", false, true)]
    [InlineData("http://127.0.0.1:4566/", false, true)]
    [InlineData("ftp://aws-stack-local:4566/", true, false)]
    [InlineData("http://user:secret@aws-stack-local:4566/", true, false)]
    public void AcceptsHttpOnNonLoopbackHostOnlyWhenAllowed(string endpoint, bool allowHttp, bool accepted)
    {
        // Arrange
        var configuration = Config("DISTRIBUTED", endpoint);
        var services = new ServiceCollection();

        // Act
        var exception = Record.Exception(() => services.AddMatchmakingServices(configuration, allowHttp, requireSignedRequests: false));

        // Assert
        var succeeded = exception == null;
        Assert.Equal(accepted, succeeded);
        if (!accepted)
        {
            Assert.IsType<InvalidOperationException>(exception);
        }
    }

    [Theory]
    [InlineData("https://gateway.example/dev/", null, true, false)]
    [InlineData("https://gateway.example/dev/", "eu-central-1", true, true)]
    [InlineData("https://gateway.example/dev/", null, false, true)]
    [InlineData("http://127.0.0.1:4566/", null, true, true)]
    public void RequiresSigningRegionForRemoteGatewayWhenSigningIsRequired(string endpoint, string? region, bool requireSignedRequests, bool accepted)
    {
        // Arrange
        var configuration = Config("DISTRIBUTED", endpoint, region);
        var services = new ServiceCollection();

        // Act
        var exception = Record.Exception(() => services.AddMatchmakingServices(configuration, allowHttp: false, requireSignedRequests));

        // Assert
        var succeeded = exception == null;
        Assert.Equal(accepted, succeeded);
        if (!accepted)
        {
            Assert.IsType<InvalidOperationException>(exception);
        }
    }

    [Theory]
    [InlineData("eu-central-1")]
    [InlineData(null)]
    public async Task SignsCacheRequestsOnlyWhenRegionIsConfigured(string? region)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        HttpRequestMessage? observed = null;
        using var gateway = new RecordingHandler(request => observed = request);
        var services = new ServiceCollection();
        var credentials = new BasicAWSCredentials("AKIDTEST", "secret");
        services.AddKeyedSingleton<AWSCredentials>(nameof(LobbyClient), credentials);
        services.AddMatchmakingServices(Config("DISTRIBUTED", "https://gateway.example/dev/", region), allowHttp: false, requireSignedRequests: false);
        // Replace the network handler; the signing handler stays in the pipeline.
        services.AddHttpClient(nameof(LobbyClient)).ConfigurePrimaryHttpMessageHandler(() => gateway);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(LobbyClient));
        var command = JsonContent.Create(new DistLobbyCommand(Guid.NewGuid()));

        // Act
        using var response = await client.PostAsync($"lobby/{LobbyCommands.Status}", command, token);

        // Assert
        Assert.NotNull(observed);
        var authorization = observed.Headers.Authorization;
        if (region == null)
        {
            Assert.Null(authorization);
            return;
        }
        Assert.NotNull(authorization);
        Assert.Equal("AWS4-HMAC-SHA256", authorization.Scheme);
        Assert.Contains($"/{region}/execute-api/aws4_request", authorization.Parameter);
    }

    [Fact]
    public async Task HungCacheRequestTimesOutPerAttemptAndStopsAfterTheConfiguredAttempts()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var attempts = 0;
        using var gateway = new HangingHandler(() => Interlocked.Increment(ref attempts));
        var settings = new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TIMEOUT_SECONDS"] = "1",
            ["GAME_SERVICE:CACHE_MAX_RETRY_ATTEMPTS"] = "2",
            ["GAME_SERVICE:CACHE_RETRY_BASE_DELAY_MILLISECONDS"] = "0"
        };
        var services = new ServiceCollection();
        services.AddMatchmakingServices(Config("DISTRIBUTED", "https://gateway.example/dev/", settings: settings), allowHttp: false, requireSignedRequests: false);
        // Replace the network handler with one that never answers.
        services.AddHttpClient(nameof(LobbyClient)).ConfigurePrimaryHttpMessageHandler(() => gateway);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredKeyedService<IDistCacheClient>(typeof(LobbyCommands));
        var watch = Stopwatch.StartNew();

        // Act
        var failure = await Record.ExceptionAsync(() =>
            client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Lobbies, new DistLobbyCommand(), null, token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal(2, Volatile.Read(ref attempts));
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("GAME_SERVICE:CACHE_TIMEOUT_SECONDS", "0")]
    [InlineData("GAME_SERVICE:CACHE_MAX_RETRY_ATTEMPTS", "0")]
    [InlineData("GAME_SERVICE:CACHE_RETRY_BASE_DELAY_MILLISECONDS", "-1")]
    [InlineData("GAME_SERVICE:WORKER_IDLE_TIMEOUT_SECONDS", "329")]
    public void RejectsDistributedSettingsOutOfRange(string key, string value)
    {
        // Arrange
        var settings = new Dictionary<string, string?> { [key] = value };
        var configuration = Config("DISTRIBUTED", "https://gateway.example/dev/", settings: settings);

        // Act
        var exception = Record.Exception(() => new ServiceCollection().AddMatchmakingServices(configuration, allowHttp: false, requireSignedRequests: false));

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains(key.Replace(":", "__"), exception.Message);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("LOCAL", "330", null)]
    [InlineData("DISTRIBUTED", null, 600)]
    [InlineData("DISTRIBUTED", "330", 330)]
    public void RegistersWorkerActivityGateThatOnlyParksDistributedWorkers(string? selection, string? idleTimeout, int? expectedSeconds)
    {
        // Arrange
        var services = new ServiceCollection();
        var settings = new Dictionary<string, string?>();
        if (idleTimeout != null)
        {
            settings["GAME_SERVICE:WORKER_IDLE_TIMEOUT_SECONDS"] = idleTimeout;
        }

        var endpoint = selection == "DISTRIBUTED" ? "http://127.0.0.1/" : null;
        var expected = expectedSeconds.HasValue ? TimeSpan.FromSeconds(expectedSeconds.Value) : (TimeSpan?)null;

        // Act
        services.AddMatchmakingServices(Config(selection, endpoint, settings: settings), allowHttp: false, requireSignedRequests: true);
        using var provider = services.BuildServiceProvider();
        var gate = provider.GetRequiredService<WorkerActivityGate>();

        // Assert
        Assert.Equal(expected, gate.IdleTimeout);
        Assert.True(gate.IsActive);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("LOCAL", "7", null)]
    [InlineData("DISTRIBUTED", null, 5)]
    [InlineData("DISTRIBUTED", "7", 7)]
    public void RegistersLobbyCleanupBudgetOfOneCacheRequestTimeoutOnlyForDistributed(string? selection, string? cacheTimeout, int? expectedSeconds)
    {
        // Arrange
        var services = new ServiceCollection();
        var settings = new Dictionary<string, string?>();
        if (cacheTimeout != null)
        {
            settings["GAME_SERVICE:CACHE_TIMEOUT_SECONDS"] = cacheTimeout;
        }

        var endpoint = selection == "DISTRIBUTED" ? "http://127.0.0.1/" : null;
        var expected = expectedSeconds.HasValue ? TimeSpan.FromSeconds(expectedSeconds.Value) : (TimeSpan?)null;

        // Act
        services.AddMatchmakingServices(Config(selection, endpoint, settings: settings), allowHttp: false, requireSignedRequests: true);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetService<LobbyCleanupOptions>();

        // Assert
        Assert.Equal(expected, options?.Timeout);
    }

    [Fact]
    public void MinimumWorkerIdleTimeoutCoversTheLongestDeadlineAndDisconnectGrace()
    {
        // Act
        var minimum = MatchmakingServiceExtensions.MinimumWorkerIdleTimeout();

        // Assert
        var longestTurn = TurnDeadlineRules.Duration(TurnDeadlineAction.PlayTurn, MatchModus.Bot);
        Assert.Equal(longestTurn + TurnDeadlineRules.DisconnectGrace, minimum);
        Assert.Equal(TimeSpan.FromSeconds(330), minimum);
    }

    private static IConfiguration Config(string? mode, string? endpoint, string? region = null, Dictionary<string, string?>? settings = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = mode,
            ["REPOSITORY:BASEURL"] = endpoint,
            ["REPOSITORY:REGION"] = region
        };
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class HangingHandler(Action onAttempt) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onAttempt();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The hanging gateway never answers.");
        }
    }

    private sealed class RecordingHandler(Action<HttpRequestMessage> record) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            record(request);
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            return Task.FromResult(response);
        }
    }
}
