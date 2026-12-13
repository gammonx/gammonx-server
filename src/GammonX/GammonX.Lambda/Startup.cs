using Amazon.DynamoDBv2;

using DotNetEnv;

using GammonX.DynamoDb;
using GammonX.DynamoDb.Extensions;
using GammonX.DynamoDb.Repository;

using GammonX.DynamoDb.Services;

using GammonX.Lambda.Handlers;
using GammonX.Models.Contracts;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GammonX.Lambda
{
	public static class Startup
	{
		private static IServiceProvider? _provider;

		/// <summary>
		/// Creates the configured tables on a local DynamoDB endpoint (DynamoDB Local or LocalStack).
		/// Does nothing against AWS, where the tables and the cache table TTL are provisioned by the infrastructure.
		/// </summary>
		/// <param name="services">Service provider with the DynamoDB options and client.</param>
		/// <returns>A task completing once the local tables are usable.</returns>
		public static async Task ConfigureDynamoDbTableAsync(IServiceProvider services)
		{
            using (var scope = services.CreateScope())
            {
                var options = services.GetRequiredService<IOptions<DynamoDbOptions>>().Value;
                // Same rule as the client setup: no region means a local endpoint. In AWS the initializer would
                // need DescribeTable/CreateTable permissions on every cold start and must not create tables.
                var isLocalEndpoint = string.IsNullOrEmpty(options.REGION);
                var initializeTables = options.Required && isLocalEndpoint;
                if (initializeTables)
                {
                    var dynamoClient = scope.ServiceProvider.GetRequiredService<IAmazonDynamoDB>();
                    await DynamoDbInitializer.EnsureTablesExistAsync(dynamoClient, options);
                }
            }
        }

		internal static void AddLobbyServices(IServiceCollection services, IConfiguration configuration)
		{
			services.AddSingleton(configuration);
			services.AddSingleton(TimeProvider.System);
			services.AddTransient<LobbyRepository>();
			services.AddKeyedTransient<ICacheRepository>(typeof(LobbyCommands), (provider, _) => provider.GetRequiredService<LobbyRepository>());
            services.AddKeyedTransient<ICacheRepository, SessionRepository>(typeof(SessionCommands));
            services.AddKeyedTransient<IApiLambdaHandler, SessionHandler>(typeof(SessionHandler));
			services.AddKeyedTransient<IApiLambdaHandler, LobbyHandler>(typeof(LobbyHandler));
			services.AddKeyedTransient<ICacheRepository, AnalysisCacheRepository>(typeof(AnalysisCommands));
			services.AddKeyedTransient<IApiLambdaHandler, AnalysisHandler>(typeof(AnalysisHandler));
		}

		public static IServiceProvider Configure()
		{
			if (_provider != null)
			{
				return _provider;
			}

			var services = new ServiceCollection();

            // -------------------------------------------------------------------------------
            // ENVIRONMENT SETUP
            // -------------------------------------------------------------------------------
            var isDocker = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
			// we only want to load the .env files if ran outside of docker.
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
			// -------------------------------------------------------------------------------
			// CONFIGURATION SETUP
			// -------------------------------------------------------------------------------
			var configuration = new ConfigurationBuilder()
				.AddEnvironmentVariables()
				.Build();
			// -------------------------------------------------------------------------------
			// SERVICES SETUP
			// -------------------------------------------------------------------------------
			services.AddKeyedTransient<ISqsLambdaHandler, MatchCompletedHandler>(LambdaFunctions.MatchCompletedFunc);
			services.AddKeyedTransient<ISqsLambdaHandler, GameCompletedHandler>(LambdaFunctions.GameCompletedFunc);
			services.AddKeyedTransient<ISqsLambdaHandler, PlayerRatingUpdatedHandler>(LambdaFunctions.PlayerRatingUpdatedFunc);
			services.AddKeyedTransient<ISqsLambdaHandler, PlayerStatsUpdatedHandler>(LambdaFunctions.PlayerStatsUpdatedFunc);
			services.AddKeyedTransient<ISqsLambdaHandler, PlayerCreatedHandler>(LambdaFunctions.PlayerCreatedFunc);

			// The lobby, session and analysis cache routes serve the DISTRIBUTED game service only. Without them the routes return 404.
			var awsConfig = configuration.GetSection("AWS");
			var dynamoDbOptions = awsConfig.Get<DynamoDbOptions>() ?? new DynamoDbOptions();
			if (dynamoDbOptions.IsDistributedCache)
			{
				AddLobbyServices(services, configuration);
			}

			services.AddKeyedTransient<IApiLambdaHandler, GetPlayerRatingHandler>(typeof(GetPlayerRatingHandler));
			services.AddKeyedTransient<IApiLambdaHandler, GetPlayerGamesHandler>(typeof(GetPlayerGamesHandler));
			services.AddKeyedTransient<IApiLambdaHandler, GetPlayerMatchesHandler>(typeof(GetPlayerMatchesHandler));
			services.AddKeyedTransient<IApiLambdaHandler, GetMatchHistoryHandler>(typeof(GetMatchHistoryHandler));
			services.AddKeyedTransient<IApiLambdaHandler, AuthConfigHandler>(typeof(AuthConfigHandler));
			// -------------------------------------------------------------------------------
			// DATABASE SETUP
			// -------------------------------------------------------------------------------
			services.AddConditionalDynamoDb(awsConfig);

			_provider = services.BuildServiceProvider();

			return _provider;
		}
	}
}
