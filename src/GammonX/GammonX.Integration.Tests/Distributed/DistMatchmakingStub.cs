using System.Collections.Concurrent;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb;
using GammonX.DynamoDb.Extensions;
using GammonX.DynamoDb.Repository;
using GammonX.Lambda;
using GammonX.Lambda.Handlers;

using GammonX.Models.Contracts;

using GammonX.Server.Controllers;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

using Moq;

namespace GammonX.Integration.Tests.Distributed;

internal sealed class DistMatchmakingStub : IAsyncDisposable
{
    private readonly string _table = $"test-matchmaking-{Guid.NewGuid():N}";
    private readonly string? _storageTable;
    private readonly string _signingKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly WebApplication _gateway;
    private readonly Dictionary<Uri, Process> _servers = new();
    private readonly ILambdaContext _context;
    private int _cacheRequests;
    private int _sessionReads;
    private int _historyWrites;
    private int _countConflicts;
    private int _dropJoin;
    private string? _dropCommit;

    internal ConcurrentDictionary<Guid, double> Ratings { get; } = new();
    internal ConcurrentDictionary<Guid, int> RatingReads { get; } = new();
    internal bool FailStatusReads { get; set; }
    internal int CacheRequests => Volatile.Read(ref _cacheRequests);
    internal int SessionReads => Volatile.Read(ref _sessionReads);
    internal int HistoryWrites => Volatile.Read(ref _historyWrites);
    internal int PendingCountConflicts => Volatile.Read(ref _countConflicts);
    internal Func<CancellationToken, Task>? BeforeTimeoutCommit { get; set; }
    internal HttpClient Gateway { get; } = new();
    internal Guid? DroppedRequest { get; private set; }
    internal AdjustableClock Clock { get; } = new();

    internal DistMatchmakingStub(bool withHistoricalStorage = false)
    {
        _storageTable = withHistoricalStorage ? $"{_table}-storage" : null;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AWS:CACHE_TYPE"] = "DISTRIBUTED",
            ["AWS:DYNAMODB_CACHE_TABLENAME"] = _table,
            ["AWS:DYNAMODB_SERVICEURL"] = "http://127.0.0.1:8000",
            ["AWS:DYNAMODB_TABLENAME"] = _storageTable ?? "",
            ["AWS:AWS_ACCESS_KEY_ID"] = "local",
            ["AWS:AWS_SECRET_ACCESS_KEY"] = "local",
            ["AWS:REGION"] = "",
        });
        Startup.AddLobbyServices(builder.Services, builder.Configuration);
        if (withHistoricalStorage)
        {
            builder.Services.AddKeyedTransient<ISqsLambdaHandler, GameCompletedHandler>(LambdaFunctions.GameCompletedFunc);
            builder.Services.AddKeyedTransient<ISqsLambdaHandler, MatchCompletedHandler>(LambdaFunctions.MatchCompletedFunc);
            builder.Services.AddKeyedTransient<ISqsLambdaHandler, PlayerRatingUpdatedHandler>(LambdaFunctions.PlayerRatingUpdatedFunc);
        }
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddConditionalDynamoDb(builder.Configuration.GetSection("AWS"));
        // Wraps the repository so tests can simulate concurrent transactions on the shared session count.
        builder.Services.AddScoped<IDynamoDbRepository>(provider =>
            new ContentionInjectingRepository(provider.GetRequiredService<DynamoDbRepository>(), this));
        _context = new TestLambdaContext { Logger = Mock.Of<ILambdaLogger>(), RemainingTime = TimeSpan.FromMinutes(1) };
        _gateway = builder.Build();
        _gateway.MapPost("/lobby/{operation}", DispatchAsync);
        _gateway.MapPost("/session/{operation}", DispatchAsync);
        _gateway.MapGet("/players/{id:guid}/rating/{variant}/{type}", (Guid id) =>
        {
            RatingReads.AddOrUpdate(id, 1, (_, count) => count + 1);
            var recorded = Ratings.TryGetValue(id, out var rating);
            return Results.Json(new { Rating = recorded ? rating : 1200, HasRecordedRating = recorded });
        });
    }

    internal async Task StartAsync(CancellationToken token)
    {
        await Startup.ConfigureDynamoDbTableAsync(_gateway.Services);
        await _gateway.StartAsync(token);
        Gateway.BaseAddress = new Uri(_gateway.Urls.Single());
    }

    internal async Task<T?> ReadAsync<T>(Guid id, string sortKey, CancellationToken token) where T : class
    {
        using var scope = _gateway.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDynamoDbRepository>().ReadAsync<T>(id, sortKey, token);
    }

    internal async Task<List<Dictionary<string, AttributeValue>>> ReadCachePartitionAsync(string partitionKey, CancellationToken token)
    {
        var dynamoDb = _gateway.Services.GetRequiredService<IAmazonDynamoDB>();
        var query = new QueryRequest
        {
            TableName = _table,
            ConsistentRead = true,
            KeyConditionExpression = "PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new(partitionKey) }
        };
        return (await dynamoDb.QueryAsync(query, token)).Items;
    }

    /// <summary>
    /// Writes raw items into the cache table, bypassing the Lambda's commands.
    /// </summary>
    /// <param name="items">The item attributes to write.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task completing when every item is stored.</returns>
    internal async Task PutCacheItemsAsync(IEnumerable<Dictionary<string, AttributeValue>> items, CancellationToken token)
    {
        var dynamoDb = _gateway.Services.GetRequiredService<IAmazonDynamoDB>();
        foreach (var item in items)
        {
            var put = new PutItemRequest { TableName = _table, Item = item };
            await dynamoDb.PutItemAsync(put, token);
        }
    }

    /// <summary>
    /// Makes the next <paramref name="count"/> cache transactions that update the session count fail with
    /// <c>TransactionConflict</c>, as if another session transaction had touched the same item.
    /// </summary>
    /// <param name="count">The number of transactions to fail.</param>
    internal void FailNextSessionCountTransactions(int count)
    {
        Volatile.Write(ref _countConflicts, count);
    }

    internal Task<SQSBatchResponse> DispatchResultsAsync(SQSEvent messages)
    {
        return GammonX.Lambda.Program.HandleSqsEventAsync(_context, _gateway.Services, messages);
    }

    internal async Task VerifyHistoricalItemAsync(string partitionKey, string sortKey, CancellationToken token)
    {
        var storageTable = Assert.IsType<string>(_storageTable);
        var dynamoDb = _gateway.Services.GetRequiredService<IAmazonDynamoDB>();
        var key = new Dictionary<string, AttributeValue> { ["PK"] = new(partitionKey), ["SK"] = new(sortKey) };
        Assert.True((await dynamoDb.GetItemAsync(storageTable, key, true, token)).IsItemSet);
        Assert.False((await dynamoDb.GetItemAsync(_table, key, true, token)).IsItemSet);
    }

    internal void DropNextJoin()
    {
        Interlocked.Exchange(ref _dropJoin, 1);
    }

    internal void DropCommitResponses(Guid requestId)
    {
        Volatile.Write(ref _dropCommit, requestId == Guid.Empty ? null : requestId.ToString("D"));
    }

    internal async Task<DistLobbyResult> CommandAsync(string operation, DistLobbyCommand command, Guid? actor, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/lobby/" + operation) { Content = JsonContent.Create(command) };
        if (actor.HasValue)
        {
            request.Headers.Add("X-GammonX-Player", actor.Value.ToString("D"));
        }
        using var response = await Gateway.SendAsync(request, token);
        return await response.Content.ReadFromJsonAsync<DistLobbyResult>(token) ?? throw new InvalidDataException();
    }

    internal async Task<HttpClient> StartGameServerAsync(CancellationToken token, bool distributed = true)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        listener.Stop();
        var launch = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        launch.ArgumentList.Add(typeof(MatchesController).Assembly.Location);
        // Isolate these children from developer credentials and from other integration test settings.
        foreach (var key in launch.Environment.Keys.Where(key => new[] { "AWS", "REPOSITORY", "WORK_QUEUE", "COGNITO",
            "JWT_", "GAME_SERVICE", "BOT_SERVICE", "ASPNETCORE", "CACHE" }.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            launch.Environment.Remove(key);
        }
        launch.Environment["ASPNETCORE_URLS"] = address;
        launch.Environment["DOTNET_RUNNING_IN_CONTAINER"] = "true";
        launch.Environment["GAME_SERVICE__CACHE_TYPE"] = distributed ? "DISTRIBUTED" : "LOCAL";
        launch.Environment["BOT_SERVICE__MARS"] = address;
        launch.Environment["REPOSITORY__BASEURL"] = Gateway.BaseAddress!.AbsoluteUri;
        launch.Environment["JWT_SECRET"] = _signingKey;
        var process = Process.Start(launch)!;
        var serverAddress = new Uri(address);
        _servers.Add(serverAddress, process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var client = new HttpClient { BaseAddress = serverAddress };
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (!process.HasExited)
            {
                try
                {
                    using var ready = await client.GetAsync("/api/matches", startup.Token);
                    Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
                    return client;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(100, startup.Token);
                }
            }
            throw new InvalidOperationException($"Game server exited with code {process.ExitCode}.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal async Task<HttpResponseMessage> PlayerRequestAsync(HttpClient server, Guid actor, string route, object body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/matches/" + route) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", PlayerToken(actor));
        return await server.SendAsync(request, token);
    }

    internal HubConnection BuildHubConnection(HttpClient server, Guid player, Guid match)
    {
        var address = new Uri(server.BaseAddress!, $"/matchhub?matchId={match:D}");
        return new HubConnectionBuilder().WithUrl(address, options => options.AccessTokenProvider = () => Task.FromResult<string?>(PlayerToken(player))).Build();
    }

    internal async Task StopGameServerAsync(HttpClient server)
    {
        if (_servers.Remove(server.BaseAddress!, out var process))
        {
            await StopAsync(process);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers.Values)
        {
            await StopAsync(server);
        }
        Gateway.Dispose();
        await _gateway.StopAsync();
        var dynamoDb = _gateway.Services.GetRequiredService<IAmazonDynamoDB>();
        foreach (var table in new[] { _table, _storageTable }.OfType<string>())
        {
            try
            {
                await dynamoDb.DeleteTableAsync(table);
            }
            catch (ResourceNotFoundException)
            {
                // Startup can fail before creating the fixture's tables.
            }
        }
        await _gateway.DisposeAsync();
    }

    private string PlayerToken(Guid actor)
    {
        var jwt = new JwtSecurityToken(claims: [new Claim("playerId", actor.ToString("D"))], expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_signingKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static async Task StopAsync(Process server)
    {
        if (!server.HasExited)
        {
            server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync();
        }

        server.Dispose();
    }

    private async Task DispatchAsync(HttpContext http)
    {
        Interlocked.Increment(ref _cacheRequests);
        if (http.Request.Path == $"/session/{SessionCommands.Read}")
        {
            Interlocked.Increment(ref _sessionReads);
        }

        if (http.Request.Path == $"/session/{SessionCommands.WriteHistory}")
        {
            Interlocked.Increment(ref _historyWrites);
        }

        if (FailStatusReads && http.Request.Path == $"/lobby/{LobbyCommands.Status}")
        {
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        using var reader = new StreamReader(http.Request.Body);
        var request = new APIGatewayProxyRequest
        {
            HttpMethod = http.Request.Method, Path = http.Request.Path,
            Headers = http.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString()),
            Body = await reader.ReadToEndAsync(http.RequestAborted)
        };
        if (BeforeTimeoutCommit is { } beforeTimeout && request.Path == $"/session/{SessionCommands.Commit}" &&
            JsonSerializer.Deserialize<DistSessionCommand>(request.Body, JsonSerializerOptions.Web)?.Deadline != null)
        {
            await beforeTimeout(http.RequestAborted);
        }

        var result = await GammonX.Lambda.Program.HandleGatewayRequestAsync(_context, _gateway.Services, request);
        if (Volatile.Read(ref _dropCommit) is { } dropCommit && request.Path == $"/session/{SessionCommands.Commit}" && result.StatusCode == 200 &&
            JsonSerializer.Deserialize<DistSessionCommand>(request.Body, JsonSerializerOptions.Web)!.RequestId.ToString("D") == dropCommit)
        {
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (request.Path == $"/lobby/{LobbyCommands.Join}" && result.StatusCode == 200 && Interlocked.Exchange(ref _dropJoin, 0) == 1)
        {
            DroppedRequest = JsonSerializer.Deserialize<DistLobbyCommand>(request.Body, JsonSerializerOptions.Web)!.RequestId;
            http.Abort();
            return;
        }
        http.Response.StatusCode = result.StatusCode;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(result.Body);
    }

    internal sealed class AdjustableClock : TimeProvider
    {
        private long _offset;

        public override DateTimeOffset GetUtcNow()
        {
            return DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offset));
        }

        internal void Advance(TimeSpan elapsed)
        {
            Interlocked.Add(ref _offset, elapsed.Ticks);
        }
    }

    private sealed class ContentionInjectingRepository(DynamoDbRepository inner, DistMatchmakingStub owner) : IDynamoDbRepository
    {
        public Task TransactWriteAsync(DynamoDbTableType tableType, IReadOnlyCollection<TransactWriteItem> operations,
            CancellationToken cancellationToken = default)
        {
            var updatesCount = operations.Any(operation => operation.Update?.Key["PK"].S == "SESSIONS");
            if (updatesCount && TakeConflict())
            {
                var reason = new CancellationReason { Code = "TransactionConflict" };
                throw new TransactionCanceledException("Simulated session count contention.") { CancellationReasons = [reason] };
            }

            return inner.TransactWriteAsync(tableType, operations, cancellationToken);
        }

        public Task<T?> ReadAsync<T>(Guid partitionId, string sortKey, CancellationToken cancellationToken = default) where T : class
        {
            return inner.ReadAsync<T>(partitionId, sortKey, cancellationToken);
        }

        public Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId)
        {
            return inner.GetItemsAsync<T>(pkId);
        }

        public Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId, string sk)
        {
            return inner.GetItemsAsync<T>(pkId, sk);
        }

        public Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId)
        {
            return inner.GetItemsByGSIPKAsync<T>(gsi1PkId);
        }

        public Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId, string gsi1SK)
        {
            return inner.GetItemsByGSIPKAsync<T>(gsi1PkId, gsi1SK);
        }

        public Task SaveAsync<T>(T item)
        {
            return inner.SaveAsync(item);
        }

        public Task<bool> DeleteAsync<T>(Guid pkId, string sk)
        {
            return inner.DeleteAsync<T>(pkId, sk);
        }

        public Task BatchDeleteAsync<T>(IEnumerable<(Guid PkId, string Sk)> keys)
        {
            return inner.BatchDeleteAsync<T>(keys);
        }

        public Task<IEnumerable<T>> GetItemsConsistentlyAsync<T>(Guid pkId, string sk)
        {
            return inner.GetItemsConsistentlyAsync<T>(pkId, sk);
        }

        public Task TransactPutAsync(IEnumerable<DynamoDbPutOperation> operations)
        {
            return inner.TransactPutAsync(operations);
        }

        public Task<QueryResponse> QueryIndexPageAsync<T>(string partition, int limit, string? upperBound = null,
            Dictionary<string, AttributeValue>? cursor = null, CancellationToken cancellationToken = default)
        {
            return inner.QueryIndexPageAsync<T>(partition, limit, upperBound, cursor, cancellationToken);
        }

        private bool TakeConflict()
        {
            var remaining = Volatile.Read(ref owner._countConflicts);
            while (remaining > 0)
            {
                var observed = Interlocked.CompareExchange(ref owner._countConflicts, remaining - 1, remaining);
                if (observed == remaining)
                {
                    return true;
                }

                remaining = observed;
            }

            return false;
        }
    }
}
