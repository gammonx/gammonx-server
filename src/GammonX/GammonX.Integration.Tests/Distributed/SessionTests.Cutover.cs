using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server;
using GammonX.Server.Contracts;
using GammonX.Server.Models;

using Microsoft.AspNetCore.SignalR.Client;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Fact]
    public async Task PublicMatchFlowSurvivesAQuiescentSwitchToDistributedAndBack()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();

        // Act
        var local = await PlayMatchAsync(distributed: false);
        Assert.Equal(0, fixture.CacheRequests);
        var distributed = await PlayMatchAsync(distributed: true);
        var distributedRequests = fixture.CacheRequests;
        var rolledBack = await PlayMatchAsync(distributed: false);

        // Assert
        Assert.Equal(3, new[] { local, distributed, rolledBack }.Distinct().Count());
        Assert.True(distributedRequests > 0);
        Assert.Equal(distributedRequests, fixture.CacheRequests);
        Assert.Null(await repository.GetPlayersMatchAsync(player, TestContext.Current.CancellationToken));
        Assert.Null(await repository.GetPlayersMatchAsync(opponent, TestContext.Current.CancellationToken));

        async Task<Guid> PlayMatchAsync(bool distributed)
        {
            using var server = await fixture.StartGameServerAsync(token, distributed);
            var playerTicket = await JoinAsync(server, player);
            var opponentTicket = await JoinAsync(server, opponent);
            var match = await PollAsync(server, player, playerTicket);
            Assert.Equal(match, await PollAsync(server, opponent, opponentTicket));
            var matchId = match.ToString("D");
            await using var first = fixture.BuildHubConnection(server, player, match);
            await using var second = fixture.BuildHubConnection(server, opponent, match);
            await first.StartAsync(token);
            await second.StartAsync(token);
            await first.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player.ToString("D"), token);
            await second.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, opponent.ToString("D"), token);

            var started = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var startSubscription = first.On<JsonElement>(ServerEventTypes.GameStartedEvent,
                response => started.TrySetResult(response.GetProperty("payload")));
            for (var attempt = 0; attempt < 15 && !started.Task.IsCompleted; attempt++)
            {
                await first.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
                if (!started.Task.IsCompleted)
                {
                    await second.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
                }
            }

            var initial = await started.Task.WaitAsync(token);
            var active = initial.GetProperty("activeTurn").GetGuid();
            Assert.Contains(active, new[] { player, opponent });
            var firstIsActive = active == player;
            var waiting = firstIsActive ? opponent : player;
            var originalPlayer = firstIsActive ? first : second;
            var originalOpponent = firstIsActive ? second : first;
            var beforeMove = await ReadGameAsync(originalPlayer, matchId);
            await MoveAsync(originalPlayer, matchId, beforeMove);
            var afterMove = await ReadGameAsync(originalPlayer, matchId);
            Assert.False(JsonElement.DeepEquals(beforeMove.GetProperty("boardState"), afterMove.GetProperty("boardState")));

            if (distributed)
            {
                var deadline = Assert.Single(await ReadDeadlinesAsync(services, match, token));
                await fixture.StopGameServerAsync(server);
                Assert.Equal(deadline, Assert.Single(await ReadDeadlinesAsync(services, match, token)));

                using var restarted = await fixture.StartGameServerAsync(token);
                await using var reconnectedPlayer = fixture.BuildHubConnection(restarted, active, match);
                await using var reconnectedOpponent = fixture.BuildHubConnection(restarted, waiting, match);
                await reconnectedPlayer.StartAsync(token);
                await reconnectedOpponent.StartAsync(token);
                var restored = await ReadGameAsync(reconnectedPlayer, matchId);
                foreach (var property in new[] { "id", "activeTurn", "turnNumber", "phase", "boardState", "diceRolls" })
                {
                    Assert.True(JsonElement.DeepEquals(afterMove.GetProperty(property), restored.GetProperty(property)), property);
                }

                await FinishMatchAsync(reconnectedPlayer, reconnectedOpponent, restored, waiting, matchId);
                Assert.Null(await repository.GetAsync(match));
                Assert.Empty(await ReadDeadlinesAsync(services, match, token));
                while ((await repository.ListPublicationsAsync(Guid.Empty, token)).Publications!.Length != 0)
                {
                    await Task.Delay(100, token);
                }
                await VerifyTicketsReleasedAsync(restarted, playerTicket, opponentTicket);
                await fixture.StopGameServerAsync(restarted);
            }
            else
            {
                await FinishMatchAsync(originalPlayer, originalOpponent, afterMove, waiting, matchId);
                await VerifyTicketsReleasedAsync(server, playerTicket, opponentTicket);
                await fixture.StopGameServerAsync(server);
            }

            return match;
        }

        async Task<Guid> JoinAsync(HttpClient server, Guid participant)
        {
            var request = new JoinRequest(participant, Normal.Variant, Normal.Mode, Normal.Type);
            using var response = await fixture.PlayerRequestAsync(server, participant, "join", request, token);
            response.EnsureSuccessStatusCode();
            var ticket = await response.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token);
            return Assert.IsType<Guid>(ticket?.Payload.QueueId);
        }

        async Task<Guid> PollAsync(HttpClient server, Guid participant, Guid ticket)
        {
            var request = new StatusRequest(participant, Normal.Mode);
            while (true)
            {
                using var response = await fixture.PlayerRequestAsync(server, participant, $"queues/{ticket:D}", request, token);
                response.EnsureSuccessStatusCode();
                var status = await response.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token);
                if (status?.Payload.MatchId is Guid match)
                {
                    return match;
                }

                Assert.Equal(TicketStatus.WaitingForOpponent, status?.Payload.Status);
                await Task.Delay(100, token);
            }
        }

        async Task VerifyTicketsReleasedAsync(HttpClient server, Guid firstTicket, Guid secondTicket)
        {
            foreach (var (participant, retiredTicket) in new[] { (player, firstTicket), (opponent, secondTicket) })
            {
                var status = new StatusRequest(participant, Normal.Mode);
                using var poll = await fixture.PlayerRequestAsync(server, participant, $"queues/{retiredTicket:D}", status, token);
                Assert.Equal(HttpStatusCode.BadRequest, poll.StatusCode);

                var ticket = await JoinAsync(server, participant);
                Assert.NotEqual(retiredTicket, ticket);
                using var cancelled = await fixture.PlayerRequestAsync(server, participant, $"queues/{ticket:D}/cancel", status, token);
                cancelled.EnsureSuccessStatusCode();
                var result = await cancelled.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token);
                Assert.Equal(TicketStatus.Discarded, result?.Payload.Status);
            }
        }

        async Task FinishMatchAsync(HubConnection active, HubConnection waiting, JsonElement state, Guid waitingId, string matchId)
        {
            for (var remainingDice = 0; remainingDice < 4 && !CanEndTurn(state); remainingDice++)
            {
                await MoveAsync(active, matchId, state);
                state = await ReadGameAsync(active, matchId);
            }

            Assert.True(CanEndTurn(state));
            await active.InvokeAsync(ServerCommands.EndTurnCommand, matchId, token);
            var next = await ReadGameAsync(waiting, matchId);
            Assert.Equal(waitingId, next.GetProperty("activeTurn").GetGuid());

            var ended = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = active.On<JsonElement>(ServerEventTypes.MatchEndedEvent,
                response => ended.TrySetResult(response.GetProperty("payload")));
            await waiting.InvokeAsync(ServerCommands.ResignMatchCommand, matchId, token);
            var result = await ended.Task.WaitAsync(token);
            Assert.Equal(matchId, result.GetProperty("id").GetGuid().ToString("D"));
        }

        async Task<JsonElement> ReadGameAsync(HubConnection client, string matchId)
        {
            var state = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var result = client.On<JsonElement>(ServerEventTypes.GameStateEvent,
                response => state.TrySetResult(response.GetProperty("payload")));
            using var error = client.On<JsonElement>(ServerEventTypes.ErrorEvent,
                response => state.TrySetException(new InvalidOperationException(response.GetRawText())));
            await client.InvokeAsync(ServerCommands.GameStateCommand, matchId, token);
            return await state.Task.WaitAsync(token);
        }

        Task MoveAsync(HubConnection client, string matchId, JsonElement state)
        {
            Assert.Contains(ServerCommands.MoveCommand, ReadAllowedCommands(state));
            var move = state.GetProperty("moveSequences")[0].GetProperty("moves")[0];
            var from = move.GetProperty("from").GetInt32();
            var to = move.GetProperty("to").GetInt32();
            return client.InvokeAsync(ServerCommands.MoveCommand, matchId, from, to, token);
        }

        static bool CanEndTurn(JsonElement state)
        {
            return ReadAllowedCommands(state).Contains(ServerCommands.EndTurnCommand);
        }

        static IEnumerable<string?> ReadAllowedCommands(JsonElement state)
        {
            return state.GetProperty("allowedCommands").EnumerateArray().Select(command => command.GetString());
        }
    }
}
