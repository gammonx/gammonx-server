using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Repository;
using GammonX.Server.Services;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Services;

public sealed class DistMatchmakingServiceTests
{
    private static readonly DistLobbyQueue RejectedQueue = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame);

    private static readonly DistLobbyQueue OtherQueue = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame);

    [Fact]
    public async Task RejectedPairStopsOnlyItsQueueAndPairsTheRemainingQueues()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var rejectedFirst = Ticket(RejectedQueue, now);
        var rejectedSecond = Ticket(RejectedQueue, now);
        var otherFirst = Ticket(OtherQueue, now);
        var otherSecond = Ticket(OtherQueue, now);
        DistLobbyTicket[] candidates = [rejectedFirst, rejectedSecond, otherFirst, otherSecond];
        var client = new LobbyCacheClient(candidates, rejectedTicketId: rejectedFirst.Id);
        var service = CreateService(client);

        // Act
        await service.MatchQueuedPlayersAsync(token);

        // Assert
        Assert.Collection(client.Pairs,
            pair => Assert.Equal((rejectedFirst.Id, rejectedSecond.Id), (pair.Id, pair.OtherId)),
            pair => Assert.Equal((otherFirst.Id, otherSecond.Id), (pair.Id, pair.OtherId)));
        Assert.True(client.CountedLobbies);
    }

    private static DistMatchmakingService CreateService(IDistCacheClient client)
    {
        var clock = TimeProvider.System;
        var ratings = new SimpleRepositoryClient();
        var lobbyCount = new DistLobbyCount();
        var activity = new WorkerActivityGate(clock, idleTimeout: null);
        return new DistMatchmakingService(MatchModus.Normal, client, ratings, clock, lobbyCount, activity);
    }

    private static DistLobbyTicket Ticket(DistLobbyQueue queue, DateTimeOffset now)
    {
        return new DistLobbyTicket(Guid.NewGuid(), Guid.NewGuid(), queue, now, now, Rating: 1500, MatchId: null);
    }

    /// <summary>
    /// Serves one candidate page and rejects the pairing of one ticket like Lambda does for an Invalid outcome (HTTP 400).
    /// </summary>
    private sealed class LobbyCacheClient(DistLobbyTicket[] candidates, Guid rejectedTicketId) : IDistCacheClient
    {
        public List<DistLobbyCommand> Pairs { get; } = [];

        public bool CountedLobbies { get; private set; }

        public Task<TResult> SendAsync<TCommand, TResult>(string operation, TCommand command, Guid? actor, CancellationToken token)
            where TResult : DistResultBase
        {
            var lobbyCommand = Assert.IsType<DistLobbyCommand>(command);
            DistLobbyResult result;
            switch (operation)
            {
                case LobbyCommands.Candidates:
                {
                    result = new DistLobbyResult(CacheOperationOutcome.Ok, Tickets: candidates);
                    break;
                }
                case LobbyCommands.Pair:
                {
                    Pairs.Add(lobbyCommand);
                    var rejected = lobbyCommand.Id == rejectedTicketId;
                    if (rejected)
                    {
                        throw new ArgumentException("Invalid cache request.");
                    }

                    result = new DistLobbyResult(CacheOperationOutcome.Ok);
                    break;
                }
                case LobbyCommands.Lobbies:
                {
                    CountedLobbies = true;
                    result = new DistLobbyResult(CacheOperationOutcome.Ok, Lobbies: []);
                    break;
                }
                default:
                {
                    throw new InvalidOperationException($"Unexpected cache operation '{operation}'.");
                }
            }

            return Task.FromResult((TResult)(DistResultBase)result);
        }
    }
}
