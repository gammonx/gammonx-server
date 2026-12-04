using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Services;

namespace GammonX.Server.Extensions;

internal static class MatchmakingServiceExtensions
{
    internal static void AddMatchmakingServices(this IServiceCollection services, IConfiguration configuration)
    {
        var selection = configuration["GAME_SERVICE:CACHE_TYPE"] ?? "LOCAL";
        
        // we add the local/in-memory matchmaking services
        if (string.Equals(selection, "LOCAL", StringComparison.OrdinalIgnoreCase))
        {
            AddLocalService<LocalNormalMatchmakingService>(services, MatchModus.Normal);
            AddLocalService<LocalBotMatchmakingService>(services, MatchModus.Bot);
            AddLocalService<LocalRankedMatchmakingService>(services, MatchModus.Ranked);
            AddLocalService<LocalUnknownMatchmakingService>(services, MatchModus.Unknown);
            services.AddSingleton<IMatchmakingService, LocalCompositeMatchmakingService>();
            services.AddSingleton<LocalMatchParticipation>();
            services.AddSingleton<IMatchSessionRepository, LocalMatchSessionRepository>();
            services.AddSingleton<ITurnDeadlineRegistration, LocalTurnDeadlineRegistration>();
            return;
        }

        // we add the distributed matchmaking services
        if (!string.Equals(selection, "DISTRIBUTED", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("GAME_SERVICE__CACHE_TYPE must be LOCAL or DISTRIBUTED.");
        }

        if (!Uri.TryCreate(configuration["REPOSITORY:BASEURL"], UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp)) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new InvalidOperationException("DISTRIBUTED requires an HTTPS REPOSITORY__BASEURL (HTTP is supported on loopback).");
        }

        services.AddHttpClient(nameof(LobbyClient), client =>
        {
            client.BaseAddress = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        
        services.AddKeyedSingleton<IMatchmakingService, LocalUnknownMatchmakingService>(MatchModus.Unknown);
        services.AddSingleton<DistLobbyCount>();
        services.AddKeyedSingleton<IDistCacheClient, LobbyClient>(typeof(LobbyCommands));
        services.AddKeyedSingleton<IDistCacheClient, MatchSessionClient>(typeof(SessionCommands));
        services.AddSingleton<DistMatchSessionRepository>();
        services.AddSingleton<IMatchSessionRepository>(provider => provider.GetRequiredService<DistMatchSessionRepository>());
        services.AddSingleton<ITurnDeadlineRegistration, DistTurnDeadlineRegistration>();
        services.AddHostedService<DistSessionPublicationWorker>();
        services.AddHostedService<DistTurnDeadlineWorker>();
        
        foreach (var mode in new[] { MatchModus.Normal, MatchModus.Ranked, MatchModus.Bot })
        {
            services.AddKeyedSingleton<IMatchmakingService>(mode, (provider, _) =>
                ActivatorUtilities.CreateInstance<DistMatchmakingService>(provider, mode));
        }

        services.AddSingleton<IMatchmakingService>(provider =>
            ActivatorUtilities.CreateInstance<DistMatchmakingService>(provider, MatchModus.Unknown));
    }

    private static void AddLocalService<T>(IServiceCollection services, MatchModus mode) where T : LocalMatchmakingServiceBase
    {
        services.AddKeyedSingleton<LocalMatchmakingServiceBase, T>(mode);
        services.AddKeyedSingleton<IMatchmakingService>(mode, (provider, key) => provider.GetRequiredKeyedService<LocalMatchmakingServiceBase>(key));
    }
}
