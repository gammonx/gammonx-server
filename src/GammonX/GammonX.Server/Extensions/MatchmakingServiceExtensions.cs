using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Services;

namespace GammonX.Server.Extensions;

internal static class MatchmakingServiceExtensions
{
    /// <summary>
    /// Registers the matchmaking, match session and turn deadline services selected by
    /// <c>GAME_SERVICE:CACHE_TYPE</c>.
    /// </summary>
    /// <param name="services">The service collection to register the services in.</param>
    /// <param name="configuration">The configuration providing the cache type and repository base URL.</param>
    /// <param name="allowHttp">
    /// <c>true</c> to accept a plain HTTP <c>REPOSITORY:BASEURL</c> on any host (e.g. LocalStack in Docker Compose);
    /// <c>false</c> to accept plain HTTP on loopback hosts only.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the cache type is unknown or the distributed repository base URL is missing or not allowed.
    /// </exception>
    internal static void AddMatchmakingServices(this IServiceCollection services, IConfiguration configuration, bool allowHttp)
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
            (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp && (allowHttp || endpoint.IsLoopback))) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new InvalidOperationException(
                "DISTRIBUTED requires an HTTPS REPOSITORY__BASEURL (HTTP is supported on loopback and in the Development environment).");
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
