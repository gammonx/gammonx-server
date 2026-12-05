using System.Buffers;

using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Enums;
using GammonX.Models.Helpers;

using GammonX.Server.Contracts;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Services;

using GammonX.Diagnostics.Server;

using Amazon.Runtime;

using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using MatchType = GammonX.Models.Enums.MatchType;
using GammonX.Models.Contracts;

namespace GammonX.Server.Performance;

internal sealed record RunSimulationModel(string Name, GameModus Variant, int Die1, int Die2, int HistoryEvents = 0, bool Spread = false)
{
    internal static readonly Guid Player = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid Opponent = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static readonly Guid Match = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly QueueKey RepositoryQueue = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame);

    internal int[] Rolls => Die1 == Die2 ? [Die1, Die1, Die1, Die1] : [Die1, Die2];

    internal IGameSessionModel CreateGame(bool rolled)
    {
        var game = new GameSessionFactory(new FixedDiceFactory(Die1, Die2)).Create(Match, Variant);
        game.StartGame(Player, Opponent);
        Configure(game);
        if (rolled)
        {
            game.SetDiceRolls([Die1, Die2], true);
        }
        return game;
    }

    internal void Configure(IGameSessionModel game)
    {
        if (Spread)
        {
            Array.Clear(game.BoardModel.Fields);
            for (var i = 2; i <= 16; i++)
            {
                game.BoardModel.Fields[i] = -1;
            }
            game.BoardModel.Fields[23] = 15;
        }

        var service = BoardServiceFactory.Create(Variant);
        for (var i = 0; i < HistoryEvents; i++)
        {
            service.AddRollEventToHistory(game.BoardModel, true, [1, 2]);
        }
    }

    internal static MetricsJsonHubProtocol CreateProtocol()
    {
        var options = new JsonHubProtocolOptions();
        options.PayloadSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
        return new MetricsJsonHubProtocol(Options.Create(options));
    }

    internal static InvocationMessage Message(EventGameStatePayload payload) =>
        new(ServerEventTypes.GameStateEvent, [new EventResponseContract<EventGameStatePayload>(ServerEventTypes.GameStateEvent, payload)]);

    // The complete repository command path, including per-command leases/commits and
    // actual SignalR serialization to both recipients. Hosting, timers and transport are excluded.
    internal Action PrepareTurn(RepositoryProvider repositories, bool nextActions = false)
    {
        var seats = repositories.NewSeats(RepositoryQueue);
        var repository = CreateRepository(repositories, seats, rolled: false);
        var protocol = CreateProtocol();
        var output = new ArrayBufferWriter<byte>();

        MoveModel? nextMove = null;
        return () =>
        {
            using (var command = new TurnCommand(repositories, repository, seats.Match))
            {
                command.Match.RollDices(seats.Player);
                Publish(command);
            }

            var finished = false;
            for (var step = 0; step < 4 && !finished; step++)
            {
                using var command = new TurnCommand(repositories, repository, seats.Match);
                if (command.Match.CanEndTurn(seats.Player))
                {
                    break;
                }
                var move = nextMove ?? throw new InvalidOperationException("Missing move in active payload.");
                finished = command.Match.MoveCheckers(seats.Player, move.From, move.To);
                Publish(command);
            }

            using (var command = new TurnCommand(repositories, repository, seats.Match))
            {
                if (!finished)
                {
                    if (!command.Match.CanEndTurn(seats.Player))
                    {
                        throw new InvalidOperationException("Fixture turn failed to consume its dice.");
                    }
                    command.Match.EndTurn(seats.Player);
                    Publish(command);
                }
                command.Lease.TryRemoveAsync().AsTask().GetAwaiter().GetResult();
            }

            void Publish(TurnCommand command)
            {
                command.Lease.CommitAsync().AsTask().GetAwaiter().GetResult();
                foreach (var player in new[] { seats.Player, seats.Opponent })
                {
                    output.Clear();
                    var payload = command.Match.GetGameState(player);
                    if (player == seats.Player)
                    {
                        nextMove = payload.MoveSequences.FirstOrDefault()?.Moves[0];
                    }
                    protocol.WriteMessage(nextActions ? NextActionExperiment.Message(payload) : Message(payload), output);
                }
            }
        };
    }

    /// <summary>
    /// Prepares a repeatable game-state read through the repository lease.
    /// </summary>
    /// <param name="repositories">Creates the repository that stores the prepared match.</param>
    /// <param name="activePlayer">Whether the response of the active seat or of the waiting seat is measured.</param>
    /// <returns>The query to execute for each sample; disposing it removes the prepared match.</returns>
    internal PreparedQuery PrepareQuery(RepositoryProvider repositories, bool activePlayer)
    {
        var seats = repositories.NewSeats(RepositoryQueue);
        var repository = CreateRepository(repositories, seats, rolled: true);
        var player = activePlayer ? seats.Player : seats.Opponent;

        void Query()
        {
            var lease = Acquire(repositories, repository, seats.Match);
            try
            {
                GC.KeepAlive(lease.ReadGameState(player));
            }
            finally
            {
                lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        void Remove()
        {
            using var command = new TurnCommand(repositories, repository, seats.Match);
            command.Lease.TryRemoveAsync().AsTask().GetAwaiter().GetResult();
        }

        return new PreparedQuery(Query, Remove);
    }

    /// <summary>
    /// Prepares a bot turn with observer publication after the roll, each move, and handoff.
    /// </summary>
    /// <param name="selected">Preselected sequence used for a complete bot batch.</param>
    /// <param name="eager">Whether to generate legal sequences at each playable position.</param>
    /// <param name="fallback">Whether to select a local continuation after rolling.</param>
    /// <returns>The prepared turn to execute once.</returns>
    internal Action PrepareBotTurn(MoveSequenceModel selected, bool eager, bool fallback)
    {
        var game = CreateGame(false);
        var protocol = CreateProtocol();
        var output = new ArrayBufferWriter<byte>();
        return () =>
        {
            game.SetDiceRolls([Die1, Die2], true);
            Publish();
            var sequence = fallback ? game.GetLegalMoveSequences(true).First() : selected;
            foreach (var move in sequence.Moves)
            {
                game.MoveCheckers(Player, move.From, move.To, true);
                Publish();
            }
            if (game.CanMove(true))
            {
                throw new InvalidOperationException("Recorded bot sequence left a playable die.");
            }
            game.NextTurn(Opponent);
            Publish();
        };

        void Publish()
        {
            if (eager && game.Phase is GamePhase.Rolling or GamePhase.Moving)
            {
                GC.KeepAlive(game.GetLegalMoveSequences(true));
            }
            GC.KeepAlive(((ICloneable)game).Clone());
            output.Clear();
            protocol.WriteMessage(Message(game.ToPayload(Opponent, [], true)), output);
        }
    }

    /// <summary>
    /// Creates a committed match at the benchmark fixture position.
    /// </summary>
    /// <param name="repositories">Creates the repository for the fixture dice.</param>
    /// <param name="seats">Match and player identities of the prepared match.</param>
    /// <param name="rolled">Whether to commit the fixture dice before sampling.</param>
    /// <returns>The repository containing the prepared match.</returns>
    private IMatchSessionRepository CreateRepository(RepositoryProvider repositories, MatchSeats seats, bool rolled)
    {
        var dice = new FixedDiceFactory(Die1, Die2);
        var repository = repositories.Create(dice);
        var playerConnection = new PlayerConnection(seats.Player, "one");
        var opponentConnection = new PlayerConnection(seats.Opponent, "two");

        var lease = Acquire(repositories, repository, seats.Match);
        try
        {
            var match = lease.GetOrCreateAsync(RepositoryQueue).AsTask().GetAwaiter().GetResult();
            match.JoinSession(playerConnection);
            match.JoinSession(opponentConnection);
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            Configure(match.StartMatch(seats.Player));
            if (rolled)
            {
                match.RollDices(seats.Player);
            }
            lease.CommitAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return repository;
    }

    private static IMatchSessionLease Acquire(RepositoryProvider repositories, IMatchSessionRepository repository, Guid matchId)
    {
        var task = repository.AcquireStateAsync(matchId);
        // The in-memory repository must not wait; the distributed one always waits for its cache read.
        var unexpectedWait = !repositories.Distributed && !task.IsCompletedSuccessfully;
        if (unexpectedWait)
        {
            throw new InvalidOperationException("Benchmark expects uncontended synchronous lease acquisition.");
        }
        return task.GetAwaiter().GetResult();
    }

    private sealed class TurnCommand : IDisposable
    {
        internal IMatchSessionLease Lease { get; }
        internal IMatchSessionModel Match { get; }

        internal TurnCommand(RepositoryProvider repositories, IMatchSessionRepository repository, Guid matchId)
        {
            Lease = Acquire(repositories, repository, matchId);
            Match = Lease.Get()!;
        }

        public void Dispose()
        {
            Lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private sealed class FixedDiceFactory(int first, int second) : IDiceServiceFactory
    {
        public IDiceService Create(DiceServiceType type) => new FixedDice(first, second);
    }

    private sealed class FixedDice(int first, int second) : IDiceService
    {
        public int[] Roll(int numberOfDice, int sidesPerDie)
        {
            if (numberOfDice != 2 || sidesPerDie != 6)
            {
                throw new InvalidOperationException("Benchmark only rolls two six-sided dice.");
            }
            return [first, second];
        }
    }
}

/// <summary>
/// Match and player identities of one prepared repository match.
/// </summary>
/// <param name="Match">Match identifier.</param>
/// <param name="Player">Active, white seat.</param>
/// <param name="Opponent">Waiting, black seat.</param>
internal readonly record struct MatchSeats(Guid Match, Guid Player, Guid Opponent);

/// <summary>
/// A repeatable repository query and the cleanup of its prepared match.
/// </summary>
/// <param name="Run">Executes one query sample.</param>
/// <param name="Remove">Removes the prepared match.</param>
internal sealed record PreparedQuery(Action Run, Action Remove) : IDisposable
{
    /// <inheritdoc />
    public void Dispose()
    {
        Remove();
    }
}

/// <summary>
/// Creates the match session repository selected by <c>--cache-type</c>.
/// </summary>
internal sealed class RepositoryProvider : IDisposable
{
    private readonly ServiceProvider? _services;

    private readonly IDistCacheClient? _sessionClient;

    private readonly IDistCacheClient? _lobbyClient;

    /// <summary>
    /// Gets a value indicating whether repositories go through the distributed cache gateway.
    /// </summary>
    public bool Distributed => _sessionClient != null;

    private RepositoryProvider(ServiceProvider? services, IDistCacheClient? sessionClient, IDistCacheClient? lobbyClient)
    {
        _services = services;
        _sessionClient = sessionClient;
        _lobbyClient = lobbyClient;
    }

    /// <summary>
    /// Creates a provider for the in-memory <see cref="LocalMatchSessionRepository"/>.
    /// </summary>
    /// <returns>The local repository provider.</returns>
    public static RepositoryProvider CreateLocal()
    {
        return new RepositoryProvider(null, null, null);
    }

    /// <summary>
    /// Creates a provider for <see cref="DistMatchSessionRepository"/> using the production cache client wiring.
    /// </summary>
    /// <param name="repositoryUrl">Cache gateway base URL (<c>REPOSITORY:BASEURL</c>).</param>
    /// <param name="region">Signing region (<c>REPOSITORY:REGION</c>), or null to send unsigned requests.</param>
    /// <returns>The distributed repository provider.</returns>
    public static RepositoryProvider CreateDistributed(string repositoryUrl, string? region)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = "DISTRIBUTED",
            ["REPOSITORY:BASEURL"] = repositoryUrl,
            ["REPOSITORY:REGION"] = region
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        // LocalStack accepts any key. Registering it first keeps the default chain from resolving a real AWS profile.
        var credentials = new BasicAWSCredentials("local", "local");
        services.AddKeyedSingleton<AWSCredentials>(nameof(LobbyClient), credentials);
        services.AddMatchmakingServices(configuration, allowHttp: true, requireSignedRequests: false);

        var provider = services.BuildServiceProvider();
        var sessionClient = provider.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var lobbyClient = provider.GetRequiredKeyedService<IDistCacheClient>(typeof(LobbyCommands));
        return new RepositoryProvider(provider, sessionClient, lobbyClient);
    }

    /// <summary>
    /// Creates an empty repository whose games roll the given dice.
    /// </summary>
    /// <param name="dice">Dice used by created and restored games.</param>
    /// <returns>A new repository instance.</returns>
    public IMatchSessionRepository Create(IDiceServiceFactory dice)
    {
        var games = new GameSessionFactory(dice);
        if (_sessionClient == null)
        {
            var matches = new MatchSessionFactory(games);
            return new LocalMatchSessionRepository(matches);
        }

        var connections = new LocalPlayerConnectionRepository();
        return new DistMatchSessionRepository(_sessionClient, games, connections);
    }

    /// <summary>
    /// Returns the identities for a new prepared match.
    /// </summary>
    /// <remarks>
    /// Local repositories are private to one preparation, so fixed IDs keep runs reproducible. The distributed
    /// cache table is shared and persistent, and a session may only start from a live lobby that reserves both
    /// players. Every distributed preparation therefore pairs two fresh players, and the lobby ID becomes the match ID.
    /// All IDs have the same serialized length, so payload sizes do not change.
    /// </remarks>
    /// <param name="queueKey">Queue of the prepared match.</param>
    /// <returns>The match and player identities.</returns>
    /// <exception cref="InvalidOperationException">The cache gateway did not pair the two players.</exception>
    public MatchSeats NewSeats(QueueKey queueKey)
    {
        if (_lobbyClient == null)
        {
            return new MatchSeats(RunSimulationModel.Match, RunSimulationModel.Player, RunSimulationModel.Opponent);
        }

        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var queue = new DistLobbyQueue(queueKey.MatchVariant, queueKey.MatchModus, queueKey.MatchType, queueKey.BotLevel);
        var first = SendLobby(LobbyCommands.Join, new DistLobbyCommand(RequestId: Guid.NewGuid(), Queue: queue), player);
        var second = SendLobby(LobbyCommands.Join, new DistLobbyCommand(RequestId: Guid.NewGuid(), Queue: queue), opponent);
        var pairCommand = new DistLobbyCommand(first.Ticket!.Id, Guid.NewGuid(), OtherId: second.Ticket!.Id);
        var paired = SendLobby(LobbyCommands.Pair, pairCommand, null);

        return new MatchSeats(paired.Lobby!.Id, player, opponent);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _services?.Dispose();
    }

    private DistLobbyResult SendLobby(string operation, DistLobbyCommand command, Guid? actor)
    {
        var result = _lobbyClient!.SendAsync<DistLobbyCommand, DistLobbyResult>(operation, command, actor, CancellationToken.None)
            .GetAwaiter().GetResult();
        if (result.Outcome != CacheOperationOutcome.Ok)
        {
            throw new InvalidOperationException($"Lobby operation '{operation}' returned {result.Outcome}.");
        }

        return result;
    }
}
