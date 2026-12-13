using Amazon.Runtime;
using Amazon.Runtime.Credentials;

using GammonX.Server.Repository;
using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using System.Net.Http.Headers;

namespace GammonX.Server.Extensions
{
    public static class RepositoryServiceExtensions
    {
        public static void AddRepositoryServices(this IServiceCollection services, IConfiguration repositoryOptions)
        {
            services.Configure<RepositoryOptions>(repositoryOptions);
            // we check manually if a real repo client config is required
            var baseUrl = Environment.GetEnvironmentVariable("REPOSITORY__BASEURL");
            if (string.IsNullOrEmpty(baseUrl))
            {
                // we setup a dummy repo client
                services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>();
                Serilog.Log.Information($"RepositoryClient: '{nameof(SimpleRepositoryClient)}'");
                return;
            }

            Serilog.Log.Information("RepositoryClient: '{ApiGatewayClientName}' BaseUrl '{BaseUrl}'", nameof(ApiGatewayClient), baseUrl);

            var repositoryClient = services.AddHttpClient<IRepositoryClient, ApiGatewayClient>((sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<RepositoryOptions>>().Value;

                client.BaseAddress = new Uri(options.BASEURL);

                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.Accept.Clear();
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            }).SetHandlerLifetime(TimeSpan.FromMinutes(5));

            // API Gateway authorizes the match history route with IAM, so the game service signs its storage requests
            // like its cache requests. Routes without IAM authorization ignore the signature.
            var signingRegion = repositoryOptions["REGION"];
            var signRequests = !string.IsNullOrWhiteSpace(signingRegion);
            if (signRequests)
            {
                // The default chain resolves environment credentials locally and the task role on ECS.
                services.TryAddKeyedSingleton<AWSCredentials>(nameof(ApiGatewayClient), (_, _) => DefaultAWSCredentialsIdentityResolver.GetCredentials());
                repositoryClient.AddHttpMessageHandler(provider =>
                {
                    var credentials = provider.GetRequiredKeyedService<AWSCredentials>(nameof(ApiGatewayClient));
                    var clock = provider.GetService<TimeProvider>() ?? TimeProvider.System;
                    return new AwsSigV4Handler(credentials, signingRegion!.Trim(), clock);
                });
            }
        }
    }
}
