using GammonX.Server.Analysis;

using Microsoft.Extensions.Options;

namespace GammonX.Server.Extensions
{
    /// <summary>
    /// Registers the live and on-demand analyses.
    /// </summary>
    public static class AnalysisServiceExtensions
    {
        /// <summary>
        /// Registers the Mars implementation of <see cref="IMatchAnalysisClient"/>, the analysis cache selected by
        /// <c>GAME_SERVICE:CACHE_TYPE</c>, the <see cref="MatchAnalysisService"/> and the <see cref="AnalysisWorker"/>.
        /// </summary>
        /// <remarks>
        /// The DISTRIBUTED cache uses the cache API client that the matchmaking services register.
        /// </remarks>
        /// <param name="services">The service collection to register the services in.</param>
        /// <param name="configuration">The configuration providing the cache type.</param>
        public static void AddAnalysisServices(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddHttpClient(MarsAnalysisClient.HttpClientName, (provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<BotServiceOptions>>().Value;
                client.BaseAddress = new Uri(options.MARS);
                client.Timeout = TimeSpan.FromSeconds(options.ANALYSIS_TIMEOUT_SECONDS);
            });
            services.AddSingleton<IMatchAnalysisClient, MarsAnalysisClient>();

            var selection = configuration["GAME_SERVICE:CACHE_TYPE"];
            var isDistributed = string.Equals(selection, "DISTRIBUTED", StringComparison.OrdinalIgnoreCase);
            if (isDistributed)
            {
                services.AddSingleton<IAnalysisCache, DistAnalysisCache>();
            }
            else
            {
                services.AddSingleton<IAnalysisCache, LocalAnalysisCache>();
            }

            services.AddSingleton<MatchAnalysisService>();
            services.AddSingleton<AnalysisWorker>();
            services.AddHostedService(provider => provider.GetRequiredService<AnalysisWorker>());
        }
    }
}
