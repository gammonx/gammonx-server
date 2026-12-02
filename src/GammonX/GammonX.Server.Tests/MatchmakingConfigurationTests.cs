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
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlayerConnectionRepository, PlayerConnectionRepository>();
        services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>();

        // Act
        Assert.Equal(distributed, services.AddMatchmakingServices(Config(selection, "http://127.0.0.1/", "test")));
        using var provider = services.BuildServiceProvider();

        // Assert
        foreach (var mode in new[] { MatchModus.Normal, MatchModus.Ranked, MatchModus.Bot })
        {
            Assert.Equal(distributed, provider.GetRequiredKeyedService<IMatchmakingService>(mode) is DistMatchmakingService);
        }
        Assert.Equal(distributed, provider.GetRequiredService<IMatchmakingService>() is DistMatchmakingService);
    }

    [Theory]
    [InlineData("other", null, null)]
    [InlineData("", null, null)]
    [InlineData("DISTRIBUTED", null, "test")]
    [InlineData("DISTRIBUTED", "https://gateway.example", null)]
    public void RejectsInvalidSelectionBeforeStartingWorkers(string mode, string? endpoint, string? token)
    {
        // Arrange
        var configuration = Config(mode, endpoint, token);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMatchmakingServices(configuration));
    }

    private static IConfiguration Config(string? mode, string? endpoint, string? token)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = mode,
            ["LIVE_STATE:BASEURL"] = endpoint,
            ["LIVE_STATE:SERVICE_TOKEN"] = token
        }).Build();
    }
}
