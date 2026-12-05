using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Models;

using GammonX.Server.Tests.Stubs;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

using Newtonsoft.Json;

using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Threading.Channels;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Hubs
{
    [Collection(MatchServerCollection.Name)]
    public class ForceRerollOnMatchStartIntegrationTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly Guid _player1Id = Guid.NewGuid();
        private readonly Guid _player2Id = Guid.NewGuid();

        public ForceRerollOnMatchStartIntegrationTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IDiceServiceFactory));
                    if (descriptor != null)
                    {
                        services.Remove(descriptor);
                    }
                    services.AddSingleton<IDiceServiceFactory>(new ForceRerollDiceFactoryStub());
                });
            });
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            // Each test builds its own host; stopping it ends its workers, which would otherwise keep polling the
            // distributed cache and slow down every later test.
            await _factory.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon)]
        [InlineData(MatchVariant.Tavli)]
        [InlineData(MatchVariant.Tavla)]
        public async Task ForceRerollOnMatchStart(MatchVariant variant)
        {
            // Arrange
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var token = timeout.Token;
            using var client = _factory.CreateClient();
            var serverUri = client.BaseAddress!.ToString().TrimEnd('/');

            var player1 = new JoinRequest(_player1Id, variant, MatchModus.Normal, MatchType.CashGame);
            var response1 = await client.PostAsJsonAsync("/game/api/matches/join", player1, token);
            var resultJson1 = await response1.Content.ReadAsStringAsync(token);
            var joinResponse1 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson1);
            var joinPayload1 = joinResponse1?.Payload;
            Assert.NotNull(joinPayload1);
            Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload1.Status);
            // Read when the connections start, after matchmaking assigned the match.
            Guid? matchId = null;
            await using var player1Connection = TestHelper.CreateHubConnection(_factory, serverUri, player1.PlayerId, () => matchId);

            var player2 = new JoinRequest(_player2Id, variant, MatchModus.Normal, MatchType.CashGame);
            var response2 = await client.PostAsJsonAsync("/game/api/matches/join", player2, token);
            var resultJson2 = await response2.Content.ReadAsStringAsync(token);
            var joinResponse2 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson2);
            var joinPayload2 = joinResponse2?.Payload;
            Assert.NotNull(joinPayload2);
            Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload2.Status);
            await using var player2Connection = TestHelper.CreateHubConnection(_factory, serverUri, player2.PlayerId, () => matchId);

            Assert.NotNull(joinPayload1.QueueId);
            Assert.NotNull(joinPayload2.QueueId);
            RequestTicketPayload? result1 = null;
            RequestTicketPayload? result2 = null;
            do
            {
                token.ThrowIfCancellationRequested();
                result1 = await client.PollAsync(player1.PlayerId, joinPayload1.QueueId.Value, MatchModus.Normal);
            }
            while (result1?.Status == TicketStatus.WaitingForOpponent);

            do
            {
                token.ThrowIfCancellationRequested();
                result2 = await client.PollAsync(player2.PlayerId, joinPayload2.QueueId.Value, MatchModus.Normal);
            }
            while (result2?.Status == TicketStatus.WaitingForOpponent);

            Assert.NotNull(result1);
            Assert.NotNull(result2);
            Assert.Equal(result1.MatchId, result2.MatchId);
            matchId = result1.MatchId;
            var connections = new[] { player1Connection, player2Connection };
            var errors = new ConcurrentQueue<string>();
            var waitingForStart = connections.Select(connection => Subscribe(connection, ServerEventTypes.MatchWaitingForStartEvent)).ToArray();
            var started = connections.Select(connection => Subscribe(connection, ServerEventTypes.MatchStartedEvent)).ToArray();
            var firstRoll = Subscribe(player1Connection, ServerEventTypes.MatchWaitingEvent);
            foreach (var connection in connections)
            {
                connection.On<object>(ServerEventTypes.ErrorEvent, error => errors.Enqueue(error.ToString()!));
                await connection.StartAsync(token);
            }

            await player1Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player1.PlayerId.ToString(), token);
            await player2Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player2.PlayerId.ToString(), token);
            foreach (var events in waitingForStart)
            {
                AssertWaitingForStart(await events.ReadAsync(token));
            }

            await player1Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            var waiting = await firstRoll.ReadAsync(token);
            Assert.Equal(5, waiting.Player1!.StartDiceRoll);
            Assert.Null(waiting.Player2!.StartDiceRoll);
            Assert.DoesNotContain(ServerCommands.StartMatchCommand, waiting.AllowedCommands);
            await player2Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            foreach (var events in waitingForStart)
            {
                AssertWaitingForStart(await events.ReadAsync(token));
            }

            // Act
            var firstReroll = player1Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            var secondReroll = player2Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            await Task.WhenAll(firstReroll, secondReroll);

            // Assert
            for (var index = 0; index < connections.Length; index++)
            {
                var match = await started[index].ReadAsync(token);
                Assert.Equal(matchId, match.Id);
                Assert.NotNull(match.GameRounds);
                Assert.Single(match.GameRounds);
                var first = match.Player1!;
                var second = match.Player2!;
                Assert.Equal(new int?[] { 1, 6 }, new[] { first.StartDiceRoll, second.StartDiceRoll }.Order());
                var winner = first.StartDiceRoll == 6 ? first.Id : second.Id;
                var recipient = index == 0 ? player1.PlayerId : player2.PlayerId;
                Assert.Equal(winner == recipient, match.AllowedCommands.Contains(ServerCommands.MoveCommand));
                Assert.Contains(ServerCommands.ResignGameCommand, match.AllowedCommands);
                Assert.Contains(ServerCommands.ResignMatchCommand, match.AllowedCommands);
            }
            Assert.Empty(errors);

            void AssertWaitingForStart(EventMatchStatePayload match)
            {
                Assert.Equal(matchId, match.Id);
                Assert.Equal($"match_{matchId}", match.GroupName);
                Assert.Equal(player1.PlayerId, match.Player1!.Id);
                Assert.Equal(player2.PlayerId, match.Player2!.Id);
                Assert.Null(match.Player1.UserName);
                Assert.Null(match.Player2.UserName);
                Assert.Null(match.Player1.StartDiceRoll);
                Assert.Null(match.Player2.StartDiceRoll);
                Assert.NotNull(match.GameRounds);
                Assert.Empty(match.GameRounds);
                Assert.Equal(1, match.GameRound);
                Assert.Equal(MatchModus.Normal, match.Modus);
                Assert.Equal(variant, match.Variant);
                Assert.Equal(MatchType.CashGame, match.Type);
                Assert.Null(match.Winner);
                Assert.Null(match.WinnerPoints);
                Assert.Null(match.Loser);
                Assert.Null(match.LoserPoints);
                Assert.Equal(3, match.AllowedCommands.Length);
                Assert.Contains(ServerCommands.StartMatchCommand, match.AllowedCommands);
                Assert.Contains(ServerCommands.ResignGameCommand, match.AllowedCommands);
                Assert.Contains(ServerCommands.ResignMatchCommand, match.AllowedCommands);
            }
        }

        private static ChannelReader<EventMatchStatePayload> Subscribe(HubConnection connection, string eventName)
        {
            var events = Channel.CreateUnbounded<EventMatchStatePayload>();
            connection.On<EventResponseContract<EventMatchStatePayload>>(eventName, response => events.Writer.TryWrite(response.Payload));
            return events.Reader;
        }
    }
}
