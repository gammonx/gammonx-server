using GammonX.Engine.Services;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Extensions;
using GammonX.Server.Repository;
using GammonX.Server.Services;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Server.Tests;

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
        services.AddSingleton<GameSessionFactory>();
        services.AddSingleton<IGameSessionFactory>(provider => provider.GetRequiredService<GameSessionFactory>());
        services.AddSingleton<IMatchSessionFactory, MatchSessionFactory>();
        services.AddSingleton<IDiceServiceFactory, DiceServiceFactory>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>();
        services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>();
        services.AddSingleton<ICancellationTokenService, LocalCancelTokenService>();
        var endpoint = distributed ? "http://127.0.0.1/" : null;

        // Act
        services.AddMatchmakingServices(Config(selection, endpoint));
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
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMatchmakingServices(configuration));
    }

    private static IConfiguration Config(string? mode, string? endpoint)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = mode,
            ["REPOSITORY:BASEURL"] = endpoint
        }).Build();
    }
}
