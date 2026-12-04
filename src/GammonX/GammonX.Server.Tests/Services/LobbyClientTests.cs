using System.Net;
using System.Net.Http.Json;

using GammonX.Models.Contracts;

using GammonX.Server.Http;
using GammonX.Server.Services;

using Moq;

namespace GammonX.Server.Tests.Services;

public sealed class LobbyClientTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TimeoutReplaysTheOriginalCommandAndDomainConflictEndsTheRequest(bool timeout)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var actor = Guid.NewGuid();
        var command = new DistLobbyCommand(Guid.NewGuid(), Guid.NewGuid());
        var observed = new List<DistLobbyCommand>();
        using var handler = new Handler(async (request, ct) =>
        {
            Assert.Equal(actor.ToString("D"), Assert.Single(request.Headers.GetValues("X-GammonX-Player")));
            Assert.Equal($"/lobby/{LobbyCommands.Cancel}", request.RequestUri!.AbsolutePath);
            observed.Add((await request.Content!.ReadFromJsonAsync<DistLobbyCommand>(ct))!);
            if (timeout && observed.Count == 1)
            {
                throw new TaskCanceledException("Simulated transport timeout.");
            }
            return new(timeout ? HttpStatusCode.OK : HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new DistLobbyResult(timeout ? CacheOperationOutcome.Ok : CacheOperationOutcome.Conflict))
            };
        });
        var client = CreateClient(handler);

        // Act
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Cancel, command, actor, token);

        // Assert
        Assert.Equal(timeout ? CacheOperationOutcome.Ok : CacheOperationOutcome.Conflict, result.Outcome);
        Assert.Equal(timeout ? 2 : 1, observed.Count);
        Assert.All(observed, sent => Assert.Equal(command, sent));
    }

    [Fact]
    public async Task CallerCancellationStopsTheInFlightRequest()
    {
        // Arrange
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var calls = 0;
        using var handler = new Handler((_, token) =>
        {
            calls++;
            cancelled.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Expected the caller's cancellation.");
        });
        var client = CreateClient(handler);

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Lobbies, new(), null, cancelled.Token));
        Assert.Equal(1, calls);
    }

    private static LobbyClient CreateClient(HttpMessageHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(value => value.CreateClient(nameof(LobbyClient))).Returns(() =>
            new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://gateway.test/") });
        var retries = new ResilientExecutor(new GameServiceOptions().CACHE_MAX_RETRY_ATTEMPTS, 0, CacheHttpClient.Ambiguous);
        var http = new CacheHttpClient(factory.Object, retries);
        return new(http);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return send(request, cancellationToken);
        }
    }
}
