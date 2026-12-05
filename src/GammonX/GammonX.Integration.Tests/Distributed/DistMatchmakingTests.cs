using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Contracts;
using GammonX.Server.Models;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Integration.Tests.Distributed;

public sealed class DistMatchmakingTests
{
    private static readonly DistLobbyQueue Normal = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicQueueContractPreservesOwnershipCancellationAndBotReuse(bool distributed)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var server = await fixture.StartGameServerAsync(token, distributed);
        var player = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        var normal = new JoinRequest(player, Normal.Variant, Normal.Mode, Normal.Type);
        var bot = normal with { MatchModus = MatchModus.Bot, BotLevel = BotLevel.Easy };

        // Act
        var admission = await SuccessAsync(player, "join", normal);
        var resume = await SuccessAsync(player, "join", normal with { BotLevel = BotLevel.Hard });
        var queue = $"queues/{admission.QueueId}";
        using var crossMode = await fixture.PlayerRequestAsync(server, player, "join", bot, token);
        using var foreignPoll = await fixture.PlayerRequestAsync(server, stranger, queue, new StatusRequest(stranger, Normal.Mode), token);
        using var foreignCancel = await fixture.PlayerRequestAsync(server, stranger, queue + "/cancel", new StatusRequest(stranger, Normal.Mode), token);
        var cancelled = await SuccessAsync(player, queue + "/cancel", new StatusRequest(player, Normal.Mode));
        var assigned = await SuccessAsync(player, "join", bot);
        var same = await SuccessAsync(player, "join", bot);
        var sharedBot = await SuccessAsync(stranger, "join", bot with { PlayerId = stranger });
        var assignedStatus = await SuccessAsync(player, $"queues/{assigned.QueueId}", new StatusRequest(player, MatchModus.Bot));
        var sharedBotStatus = await SuccessAsync(stranger, $"queues/{sharedBot.QueueId}", new StatusRequest(stranger, MatchModus.Bot));

        // Assert
        Assert.NotNull(admission.QueueId);
        Assert.Equal(admission.QueueId, resume.QueueId);
        Assert.Equal(HttpStatusCode.BadRequest, crossMode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreignPoll.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreignCancel.StatusCode);
        Assert.Equal(TicketStatus.Discarded, cancelled.Status);
        // A bot join is paired at once, but the client still receives its queue ID and polls for the match.
        Assert.Equal(TicketStatus.WaitingForOpponent, assigned.Status);
        Assert.NotNull(assigned.QueueId);
        Assert.Null(assigned.MatchId);
        Assert.Equal(assigned.QueueId, same.QueueId);
        Assert.NotEqual(assigned.QueueId, sharedBot.QueueId);
        Assert.Equal(TicketStatus.OpponentFound, assignedStatus.Status);
        Assert.NotNull(assignedStatus.MatchId);
        Assert.NotEqual(assignedStatus.MatchId, sharedBotStatus.MatchId);

        async Task<RequestTicketPayload> SuccessAsync(Guid actor, string route, object body)
        {
            using var response = await fixture.PlayerRequestAsync(server, actor, route, body, token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token))!.Payload;
        }
    }

    [Fact]
    public async Task TwoGameProcessesResumeAfterLostResponseAndResolveBothTicketsToOneLobby()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var firstServer = await fixture.StartGameServerAsync(token);
        using var secondServer = await fixture.StartGameServerAsync(token);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        fixture.DropNextJoin();

        // Act
        var ticket = await JoinAsync(firstServer, first, MatchModus.Normal);
        var duplicate = await JoinAsync(secondServer, first, MatchModus.Normal);
        var opponent = await JoinAsync(secondServer, second, MatchModus.Normal);
        var firstMatch = await PollAsync(secondServer, first, ticket.QueueId!.Value, MatchModus.Normal);
        var secondMatch = await PollAsync(firstServer, second, opponent.QueueId!.Value, MatchModus.Normal);

        // Assert
        Assert.Equal(fixture.DroppedRequest, ticket.QueueId);
        Assert.Equal(ticket.QueueId, duplicate.QueueId);
        Assert.Equal(firstMatch, secondMatch);
        var lookup = await fixture.CommandAsync(LobbyCommands.Lobby, new(opponent.QueueId.Value), null, token);
        Assert.Equal(firstMatch, lookup.Lobby!.Id);
        Assert.Equal(first, lookup.Lobby.First);
        Assert.Equal(second, lookup.Lobby.Second);
        foreach (var suffix in new[] { "", "/cancel" })
        {
            var route = $"queues/{ticket.QueueId}{suffix}";
            using var impersonation = await fixture.PlayerRequestAsync(secondServer, second, route, new StatusRequest(first, MatchModus.Normal), token);
            Assert.Equal(HttpStatusCode.Forbidden, impersonation.StatusCode);
            using var stranger = await fixture.PlayerRequestAsync(secondServer, second, route, new StatusRequest(second, MatchModus.Normal), token);
            Assert.Equal(HttpStatusCode.BadRequest, stranger.StatusCode);
        }

        var botActors = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var botPlayers = await Task.WhenAll(JoinAsync(firstServer, botActors[0], MatchModus.Bot),
            JoinAsync(secondServer, botActors[1], MatchModus.Bot));
        var botMatches = await Task.WhenAll(PollAsync(secondServer, botActors[0], botPlayers[0].QueueId!.Value, MatchModus.Bot),
            PollAsync(firstServer, botActors[1], botPlayers[1].QueueId!.Value, MatchModus.Bot));
        Assert.All(botPlayers, result => Assert.Equal(TicketStatus.WaitingForOpponent, result.Status));
        Assert.NotEqual(botMatches[0], botMatches[1]);
        foreach (var botMatch in botMatches)
        {
            var botLobby = await fixture.CommandAsync(LobbyCommands.Lobby, new(botMatch), null, token);
            Assert.Equal(WellKnownBotPlayers.GetBotPlayerId(BotLevel.Hard), botLobby.Lobby!.Second);
        }

        fixture.FailStatusReads = true;
        using var unavailable = await fixture.PlayerRequestAsync(firstServer, first, $"queues/{ticket.QueueId}",
            new StatusRequest(first, MatchModus.Normal), token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);

        async Task<RequestTicketPayload> JoinAsync(HttpClient server, Guid actor, MatchModus mode)
        {
            using var response = await fixture.PlayerRequestAsync(server, actor, "join",
                new JoinRequest(actor, Normal.Variant, mode, Normal.Type, BotLevel.Hard), token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token))!.Payload;
        }

        async Task<Guid> PollAsync(HttpClient server, Guid actor, Guid id, MatchModus mode)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            while (true)
            {
                using var result = await fixture.PlayerRequestAsync(server, actor, $"queues/{id}", new StatusRequest(actor, mode), deadline.Token);
                result.EnsureSuccessStatusCode();
                var body = await result.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(deadline.Token);
                if (body!.Payload.MatchId is Guid matchId)
                {
                    return matchId;
                }
                await Task.Delay(100, deadline.Token);
            }
        }
    }

    [Fact]
    public async Task FreshWorkerExpiresAbandonedStateAndUsesRankedWindowsAndHistoricalRatings()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var ranked = Normal with { Mode = MatchModus.Ranked };
        fixture.Clock.Advance(TimeSpan.FromMinutes(-6));
        var abandoned = (await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(),
            Queue: Normal with { Mode = MatchModus.Bot, BotLevel = BotLevel.Hard }), Guid.NewGuid(), token)).Ticket!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(6) - TimeSpan.FromSeconds(40));
        var stale = (await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: Normal), Guid.NewGuid(), token)).Ticket!;
        fixture.Clock.Advance(TimeSpan.FromSeconds(24));
        var first = (await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: ranked, Rating: 1175), Guid.NewGuid(), token)).Ticket!;
        var second = (await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: ranked, Rating: 1350), Guid.NewGuid(), token)).Ticket!;
        fixture.Clock.Advance(TimeSpan.FromSeconds(16));
        foreach (var candidate in new[] { first, second })
        {
            await fixture.CommandAsync(LobbyCommands.Status, new(candidate.Id, Renew: true, RenewAt: fixture.Clock.GetUtcNow()), candidate.PlayerId, token);
        }
        var player = Guid.NewGuid();
        fixture.Ratings[player] = 1880;
        fixture.Ratings[WellKnownBotPlayers.GetBotPlayerId(BotLevel.Hard)] = 1875;
        fixture.Ratings[WellKnownBotPlayers.GetBotPlayerId(BotLevel.Expert)] = 1940;

        // Act
        using var server = await fixture.StartGameServerAsync(token);
        var request = new JoinRequest(player, ranked.Variant, ranked.Mode, ranked.Type, BotLevel.Easy);
        using var joined = await fixture.PlayerRequestAsync(server, player, "join", request, token);
        joined.EnsureSuccessStatusCode();
        var entry = (await joined.Content.ReadFromJsonAsync<ResponseContract<RequestTicketPayload>>(token))!.Payload;
        using var resumed = await fixture.PlayerRequestAsync(server, player, "join", request, token);
        resumed.EnsureSuccessStatusCode();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        DistLobbyResult bot;
        do
        {
            await Task.Delay(100, deadline.Token);
            bot = await fixture.CommandAsync(LobbyCommands.Lobby, new(entry.QueueId!.Value), null, deadline.Token);
        } while (bot.Outcome == CacheOperationOutcome.Missing ||
            (await fixture.CommandAsync(LobbyCommands.Status, new(abandoned.Id), abandoned.PlayerId, deadline.Token)).Outcome != CacheOperationOutcome.Missing ||
            (await fixture.CommandAsync(LobbyCommands.Status, new(stale.Id), stale.PlayerId, deadline.Token)).Outcome != CacheOperationOutcome.Missing);

        // Assert
        var lobby = (await fixture.CommandAsync(LobbyCommands.Lobby, new(first.Id), null, token)).Lobby!;
        Assert.Equal(second.PlayerId, lobby.Second);
        Assert.Equal(BotLevel.Unknown, lobby.Queue.BotLevel);
        Assert.Equal(BotLevel.Hard, bot.Lobby!.Queue.BotLevel);
        Assert.Equal(1, fixture.RatingReads[player]);
        Assert.All(new[] { BotLevel.Easy, BotLevel.Medium, BotLevel.Hard, BotLevel.Expert },
            level => Assert.True(fixture.RatingReads.ContainsKey(WellKnownBotPlayers.GetBotPlayerId(level))));
    }

    [Fact]
    public async Task RaceConditionsAreFencedAndCommittedCommandsCanBeReplayedAfterRelease()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var player = Guid.NewGuid();
        var normal = new DistLobbyCommand(RequestId: Guid.NewGuid(), Queue: Normal);
        var bot = new DistLobbyCommand(RequestId: Guid.NewGuid(), Queue: Normal with { Mode = MatchModus.Bot, BotLevel = BotLevel.Easy });

        // Act
        var admissions = await Task.WhenAll(Send(LobbyCommands.Join, normal, player), Send(LobbyCommands.Join, bot, player));

        // Assert
        Assert.Single(admissions, result => result.Outcome == CacheOperationOutcome.Conflict);
        var winner = Assert.Single(admissions, result => result.Outcome == CacheOperationOutcome.Ok).Ticket!;
        if (winner.MatchId is Guid wonMatch)
        {
            Assert.Equal(CacheOperationOutcome.Ok, (await Send(LobbyCommands.Retire, new(wonMatch, Guid.NewGuid(), Release: true))).Outcome);
        }
        else
        {
            Assert.Equal(CacheOperationOutcome.Ok, (await Send(LobbyCommands.Cancel, new(winner.Id, Guid.NewGuid()), player)).Outcome);
        }

        var direct = bot with { RequestId = Guid.NewGuid() };
        var assigned = (await Send(LobbyCommands.Join, direct, player)).Ticket!;
        var match = assigned.MatchId!.Value;
        Assert.Equal(CacheOperationOutcome.Conflict,
            (await Send(LobbyCommands.Retire, new(match, Guid.NewGuid(), Release: true, Until: fixture.Clock.GetUtcNow().AddHours(1)))).Outcome);
        await Send(LobbyCommands.Retire, new(match, Guid.NewGuid()));
        Assert.Equal(assigned.Id, (await Send(LobbyCommands.Join, direct with { RequestId = Guid.NewGuid() }, player)).Ticket!.Id);
        Assert.Equal(CacheOperationOutcome.Conflict, (await Send(LobbyCommands.Join, bot with { Queue = bot.Queue! with { BotLevel = BotLevel.Hard },
            RequestId = Guid.NewGuid() }, player)).Outcome);
        await Send(LobbyCommands.Release, new(player, Guid.NewGuid(), OtherId: match));
        var next = (await Send(LobbyCommands.Join, normal with { RequestId = Guid.NewGuid() }, player)).Ticket!;
        Assert.Equal(assigned, (await Send(LobbyCommands.Join, direct, player)).Ticket);
        Assert.Equal(CacheOperationOutcome.Missing, (await Send(LobbyCommands.Release, new(player, Guid.NewGuid(), OtherId: match))).Outcome);
        Assert.Equal(next.Id, (await Send(LobbyCommands.Status, new(next.Id), player)).Ticket!.Id);

        var opponent = Guid.NewGuid();
        var other = (await Send(LobbyCommands.Join, normal with { RequestId = Guid.NewGuid() }, opponent)).Ticket!;
        var pair = new DistLobbyCommand(next.Id, Guid.NewGuid(), OtherId: other.Id);
        var race = await Task.WhenAll(Send(LobbyCommands.Pair, pair), Send(LobbyCommands.Cancel, new(next.Id, Guid.NewGuid()), player));
        Assert.Single(race, result => result.Outcome == CacheOperationOutcome.Ok);
        if (race[0].Outcome == CacheOperationOutcome.Ok)
        {
            Assert.Equal(pair.RequestId, (await Send(LobbyCommands.Status, new(other.Id), opponent)).Ticket!.MatchId);
            Assert.Equal(race[0].Lobby, (await Send(LobbyCommands.Pair, pair)).Lobby);
            Assert.Equal(CacheOperationOutcome.Matched, race[1].Outcome);
        }
        else
        {
            Assert.Equal(CacheOperationOutcome.Missing, (await Send(LobbyCommands.Lobby, new(pair.RequestId))).Outcome);
            Assert.Null((await Send(LobbyCommands.Status, new(other.Id), opponent)).Ticket!.MatchId);
        }

        Task<DistLobbyResult> Send(string operation, DistLobbyCommand command, Guid? actor = null)
        {
            return fixture.CommandAsync(operation, command, actor, token);
        }
    }

    [Theory]
    [InlineData(LobbyCommands.Candidates)]
    [InlineData(LobbyCommands.Lobbies)]
    public async Task TamperedOrForeignCursorsAreRejected(string operation)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var cutoff = fixture.Clock.GetUtcNow();
        var query = operation == LobbyCommands.Candidates
            ? new DistLobbyCommand(Mode: MatchModus.Normal)
            : new DistLobbyCommand(Until: cutoff);
        // A ranked queue is foreign to normal candidates; a different cutoff is foreign to the lobby page.
        var foreign = operation == LobbyCommands.Candidates
            ? Cursor("QUEUE#0#1#0", null)
            : Cursor("LOBBY_EXPIRY#{0:D2}", DistCacheItem.IndexUpperBound(cutoff.AddSeconds(1)));
        var notJson = Convert.ToBase64String("not json"u8.ToArray());
        var cursors = new[] { "not base64!", notJson, foreign };

        // Act
        var outcomes = new List<CacheOperationOutcome>();
        foreach (var cursor in cursors)
        {
            var page = await fixture.CommandAsync(operation, query with { Cursor = cursor }, null, token);
            outcomes.Add(page.Outcome);
        }

        // Assert
        Assert.All(outcomes, outcome => Assert.Equal(CacheOperationOutcome.Invalid, outcome));

        static string Cursor(string partition, string? upperBound)
        {
            var cursor = new { Partition = partition, UpperBound = upperBound, Id = Guid.NewGuid(), Ticks = 1L };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(cursor);
            return Convert.ToBase64String(bytes);
        }
    }

    [Fact]
    public async Task DiscoveryPaginatesAndExpiredTicketsCannotBeRenewedOrPaired()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var tickets = new List<DistLobbyTicket>();
        for (var index = 0; index < 34; index++)
        {
            var joined = await Send(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: Normal), Guid.NewGuid());
            tickets.Add(joined.Ticket!);
        }
        // A later queue of the same mode continues on the second page; another mode's queue is not listed.
        var laterQueue = Normal with { Variant = MatchVariant.Tavla, Type = MatchType.FivePointGame };
        var laterTickets = new List<DistLobbyTicket>();
        for (var index = 0; index < 2; index++)
        {
            var joined = await Send(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: laterQueue), Guid.NewGuid());
            laterTickets.Add(joined.Ticket!);
        }
        var ranked = Normal with { Mode = MatchModus.Ranked };
        Assert.Equal(CacheOperationOutcome.Ok, (await Send(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: ranked, Rating: 1200), Guid.NewGuid())).Outcome);
        var page = await Send(LobbyCommands.Candidates, new(Mode: MatchModus.Normal));
        Assert.NotNull(page.Cursor);
        var final = await Send(LobbyCommands.Candidates, new(Mode: MatchModus.Normal, Cursor: page.Cursor));
        Assert.Null(final.Cursor);
        var expected = tickets.Concat(laterTickets).Select(ticket => ticket.Id);
        Assert.Equal(expected, page.Tickets!.Concat(final.Tickets!).Select(ticket => ticket.Id));
        Assert.Equal(CacheOperationOutcome.Invalid, (await Send(LobbyCommands.Candidates, new(Mode: MatchModus.Ranked, Cursor: page.Cursor))).Outcome);
        Assert.Equal(CacheOperationOutcome.Invalid, (await Send(LobbyCommands.Candidates, new(Queue: Normal, Mode: MatchModus.Normal))).Outcome);

        // Act
        // The clock follows wall time, so measure from the joins: under load the 37 joins above take seconds, and that
        // time must neither expire the first ticket before its renewal nor keep the last one alive afterwards.
        var fresh = tickets[0];
        var stale = tickets[^1];
        var renewalDue = fresh.LastSeenAt.AddSeconds(25) - fixture.Clock.GetUtcNow();
        fixture.Clock.Advance(renewalDue);
        var poll = new DistLobbyCommand(fresh.Id, Renew: true, RenewAt: fixture.Clock.GetUtcNow());
        var renewed = await Send(LobbyCommands.Status, poll, fresh.PlayerId);
        Assert.Equal(CacheOperationOutcome.Ok, renewed.Outcome);
        // The stale ticket is now past the 30 second inactivity, while the renewal keeps the first ticket alive.
        fixture.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(renewed.Ticket!.LastSeenAt, (await Send(LobbyCommands.Status, poll, fresh.PlayerId)).Ticket!.LastSeenAt);
        var renew = Send(LobbyCommands.Status, new(stale.Id, Renew: true, RenewAt: fixture.Clock.GetUtcNow()), stale.PlayerId);
        var expire = Send(LobbyCommands.Expire, new(stale.Id, Guid.NewGuid()));
        var pair = Send(LobbyCommands.Pair, new(stale.Id, Guid.NewGuid(), OtherId: fresh.Id));
        await Task.WhenAll(renew, expire, pair);

        // Assert
        Assert.Contains((await renew).Outcome, new[] { CacheOperationOutcome.Expired, CacheOperationOutcome.Missing });
        Assert.Equal(CacheOperationOutcome.Ok, (await expire).Outcome);
        Assert.Contains((await pair).Outcome, new[] { CacheOperationOutcome.Expired, CacheOperationOutcome.Missing });
        Assert.Equal(CacheOperationOutcome.Conflict, (await Send(LobbyCommands.Expire, new(fresh.Id, Guid.NewGuid()))).Outcome);
        Assert.Equal(CacheOperationOutcome.Missing, (await Send(LobbyCommands.Participation, new(stale.PlayerId))).Outcome);
        Assert.Equal(CacheOperationOutcome.Unauthorized, (await Send(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: Normal))).Outcome);

        Task<DistLobbyResult> Send(string operation, DistLobbyCommand command, Guid? actor = null)
        {
            return fixture.CommandAsync(operation, command, actor, token);
        }
    }
}
