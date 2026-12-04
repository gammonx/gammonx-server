using System.Net;

using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Models;
using GammonX.Server.Services;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Services;

public sealed class DistMatchSessionRepositoryTests
{
    private static readonly QueueKey Queue = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame);

    [Fact]
    public async Task SecondLeaseOfSameMatchWaitsUntilFirstIsDisposed()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var repository = CreateRepository(new SessionClient());
        var matchId = Guid.NewGuid();
        var first = await repository.AcquireStateAsync(matchId, token);

        // Act
        var second = repository.AcquireStateAsync(matchId, token);
        await Task.Delay(TimeSpan.FromMilliseconds(100), token);
        var waitedWhileHeld = !second.IsCompleted;
        await first.DisposeAsync();
        await using var acquired = await second.WaitAsync(TimeSpan.FromSeconds(5), token);

        // Assert
        Assert.True(waitedWhileHeld);
    }

    [Fact]
    public async Task LeasesOfDifferentMatchesDoNotBlockEachOther()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var repository = CreateRepository(new SessionClient());
        await using var first = await repository.AcquireStateAsync(Guid.NewGuid(), token);

        // Act
        var second = repository.AcquireStateAsync(Guid.NewGuid(), token);

        // Assert
        await using var acquired = await second.WaitAsync(TimeSpan.FromSeconds(5), token);
    }

    [Fact]
    public async Task CancelledWaiterAndFailedLoadDoNotBlockLaterLeases()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var client = new SessionClient();
        var repository = CreateRepository(client);
        var matchId = Guid.NewGuid();
        var first = await repository.AcquireStateAsync(matchId, token);
        using var cancelled = new CancellationTokenSource();
        var waiter = repository.AcquireStateAsync(matchId, cancelled.Token);

        // Act
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        await first.DisposeAsync();
        client.FailNextRead = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => repository.AcquireStateAsync(matchId, token));

        // Assert
        var next = repository.AcquireStateAsync(matchId, token);
        await using var acquired = await next.WaitAsync(TimeSpan.FromSeconds(5), token);
    }

    [Fact]
    public async Task ConflictBeforeFirstCommitIsRetryable()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var client = new SessionClient();
        client.CommitOutcomes.Enqueue(CacheOperationOutcome.Conflict);
        var repository = CreateRepository(client);
        await using var lease = await repository.AcquireStateAsync(Guid.NewGuid(), token);
        await JoinPlayersAsync(lease);

        // Act
        var conflict = await Assert.ThrowsAsync<MatchSessionConflictException>(async () => await lease.CommitAsync());

        // Assert
        Assert.True(conflict.BeforeFirstCommit);
    }

    [Fact]
    public async Task ConflictAfterCommitIsNotRetryable()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var client = new SessionClient();
        client.CommitOutcomes.Enqueue(CacheOperationOutcome.Ok);
        client.CommitOutcomes.Enqueue(CacheOperationOutcome.Conflict);
        client.CommitOutcomes.Enqueue(CacheOperationOutcome.Conflict);
        var repository = CreateRepository(client);
        await using var lease = await repository.AcquireStateAsync(Guid.NewGuid(), token);
        await JoinPlayersAsync(lease);
        await lease.CommitAsync();

        // Act
        var committed = await lease.TryCommitAsync();
        var conflict = await Assert.ThrowsAsync<MatchSessionConflictException>(async () => await lease.CommitAsync());

        // Assert
        Assert.False(committed);
        Assert.False(conflict.BeforeFirstCommit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AmbiguousCommitFailureIsReconciledFromTheMutationReceipt(bool committedBeforeFailure)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var client = new SessionClient { FailNextCommitAfterApplying = committedBeforeFailure, FailNextCommitBeforeApplying = !committedBeforeFailure };
        var repository = CreateRepository(client);
        await using var lease = await repository.AcquireStateAsync(Guid.NewGuid(), token);
        await JoinPlayersAsync(lease);

        // Act
        var failure = await Record.ExceptionAsync(async () => await lease.CommitAsync());

        // Assert
        // A lost response after the commit landed is a success; a failure before it reached storage stays a failure.
        if (committedBeforeFailure)
        {
            Assert.Null(failure);
        }
        else
        {
            Assert.IsType<HttpRequestException>(failure);
        }
        Assert.Equal(1, client.ReceiptReads);
    }

    private static DistMatchSessionRepository CreateRepository(SessionClient client)
    {
        var diceServices = new DiceServiceFactory();
        var games = new GameSessionFactory(diceServices);
        var connections = new LocalPlayerConnectionRepository();
        return new DistMatchSessionRepository(client, games, connections);
    }

    private static async Task JoinPlayersAsync(IMatchSessionLease lease)
    {
        var match = await lease.GetOrCreateAsync(Queue);
        var player = new PlayerConnection(Guid.NewGuid(), "one");
        var opponent = new PlayerConnection(Guid.NewGuid(), "two");
        match.JoinSession(player);
        match.JoinSession(opponent);
    }

    private sealed class SessionClient : IDistCacheClient
    {
        private long _revision;

        /// <summary>
        /// Gets the outcomes returned by successive commit requests.
        /// </summary>
        public Queue<CacheOperationOutcome> CommitOutcomes { get; } = new();

        /// <summary>
        /// Gets or sets a value indicating whether the next read fails with a transport error.
        /// </summary>
        public bool FailNextRead { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the next commit is stored but its response is lost (HTTP 503).
        /// </summary>
        public bool FailNextCommitAfterApplying { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the next commit fails with HTTP 503 before it is stored.
        /// </summary>
        public bool FailNextCommitBeforeApplying { get; set; }

        /// <summary>
        /// Gets the number of mutation receipt reads.
        /// </summary>
        public int ReceiptReads { get; private set; }

        private long? _appliedRevision;

        public Task<TResult> SendAsync<TCommand, TResult>(string operation, TCommand command, Guid? actor, CancellationToken token)
            where TResult : DistResultBase
        {
            if (operation == SessionCommands.Read && FailNextRead)
            {
                FailNextRead = false;
                throw new HttpRequestException("Simulated cache failure.");
            }

            if (operation == SessionCommands.Commit && (FailNextCommitAfterApplying || FailNextCommitBeforeApplying))
            {
                if (FailNextCommitAfterApplying)
                {
                    _appliedRevision = ++_revision;
                }

                FailNextCommitAfterApplying = false;
                FailNextCommitBeforeApplying = false;
                throw new HttpRequestException("Simulated lost response.", null, HttpStatusCode.ServiceUnavailable);
            }

            if (operation == SessionCommands.ReadMutation)
            {
                ReceiptReads++;
                DistSessionResult receipt = _appliedRevision is { } applied
                    ? new(CacheOperationOutcome.Ok, Revision: applied)
                    : new(CacheOperationOutcome.Missing);
                return Task.FromResult((TResult)(DistResultBase)receipt);
            }

            DistSessionResult result = operation switch
            {
                SessionCommands.Read => new(CacheOperationOutcome.Missing),
                SessionCommands.Commit => new(CommitOutcomes.Dequeue(), Revision: ++_revision),
                _ => new(CacheOperationOutcome.Ok)
            };
            return Task.FromResult((TResult)(DistResultBase)result);
        }
    }
}
