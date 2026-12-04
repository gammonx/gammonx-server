using Amazon.Runtime;
using Amazon.Runtime.Credentials;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Http;
using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection.Extensions;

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
    /// <param name="requireSignedRequests">
    /// <c>true</c> to require <c>REPOSITORY:REGION</c>, which enables SigV4 signing of cache requests, for every
    /// non-loopback gateway; <c>false</c> to allow unsigned cache requests (e.g. the Development environment).
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the cache type is unknown, the distributed repository base URL is missing or not allowed,
    /// request signing is required but not configured, or a cache client timeout or retry setting is out of range.
    /// </exception>
    internal static void AddMatchmakingServices(this IServiceCollection services, IConfiguration configuration, bool allowHttp, bool requireSignedRequests)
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

        // API Gateway authorizes the lobby and session routes with IAM. Only Development and loopback test
        // gateways may skip signing; everywhere else the game service must prove its identity.
        var signingRegion = configuration["REPOSITORY:REGION"];
        var signRequests = !string.IsNullOrWhiteSpace(signingRegion);
        var unsignedRejected = !signRequests && requireSignedRequests && !endpoint.IsLoopback;
        if (unsignedRejected)
        {
            throw new InvalidOperationException(
                "DISTRIBUTED requires REPOSITORY__REGION to sign cache requests with AWS credentials (unsigned requests are supported on loopback and in the Development environment).");
        }

        var cacheOptions = configuration.GetSection("GAME_SERVICE").Get<GameServiceOptions>() ?? new GameServiceOptions();
        ValidateCacheClientOptions(cacheOptions);

        var cacheClient = services.AddHttpClient(nameof(LobbyClient), client =>
        {
            client.BaseAddress = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/");
            // Bounds each attempt; with retries a request takes at most attempts x timeout plus the backoff delays.
            client.Timeout = TimeSpan.FromSeconds(cacheOptions.CACHE_TIMEOUT_SECONDS);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        if (signRequests)
        {
            // The default chain resolves environment credentials locally and the task role on ECS.
            services.TryAddKeyedSingleton<AWSCredentials>(nameof(LobbyClient), (_, _) => DefaultAWSCredentialsIdentityResolver.GetCredentials());
            cacheClient.AddHttpMessageHandler(provider =>
            {
                var credentials = provider.GetRequiredKeyedService<AWSCredentials>(nameof(LobbyClient));
                var clock = provider.GetService<TimeProvider>() ?? TimeProvider.System;
                return new AwsSigV4Handler(credentials, signingRegion!.Trim(), clock);
            });
        }

        services.AddSingleton(provider =>
        {
            var clients = provider.GetRequiredService<IHttpClientFactory>();
            var retries = new ResilientExecutor(cacheOptions.CACHE_MAX_RETRY_ATTEMPTS, cacheOptions.CACHE_RETRY_BASE_DELAY_MILLISECONDS,
                CacheHttpClient.Ambiguous);
            return new CacheHttpClient(clients, retries);
        });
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

    /// <summary>
    /// Validates the timeout and retry settings of the distributed cache client.
    /// </summary>
    /// <param name="options">The game service options providing the cache client settings.</param>
    /// <exception cref="InvalidOperationException">Thrown if a setting is out of range.</exception>
    internal static void ValidateCacheClientOptions(GameServiceOptions options)
    {
        if (options.CACHE_TIMEOUT_SECONDS < 1)
        {
            throw new InvalidOperationException("GAME_SERVICE__CACHE_TIMEOUT_SECONDS must be at least 1.");
        }

        if (options.CACHE_MAX_RETRY_ATTEMPTS < 1)
        {
            throw new InvalidOperationException("GAME_SERVICE__CACHE_MAX_RETRY_ATTEMPTS must be at least 1.");
        }

        if (options.CACHE_RETRY_BASE_DELAY_MILLISECONDS < 0)
        {
            throw new InvalidOperationException("GAME_SERVICE__CACHE_RETRY_BASE_DELAY_MILLISECONDS cannot be negative.");
        }
    }

    private static void AddLocalService<T>(IServiceCollection services, MatchModus mode) where T : LocalMatchmakingServiceBase
    {
        services.AddKeyedSingleton<LocalMatchmakingServiceBase, T>(mode);
        services.AddKeyedSingleton<IMatchmakingService>(mode, (provider, key) => provider.GetRequiredKeyedService<LocalMatchmakingServiceBase>(key));
    }
}
