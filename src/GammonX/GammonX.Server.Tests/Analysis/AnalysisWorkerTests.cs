using GammonX.Models.Contracts;

using GammonX.Server.Analysis;

using Microsoft.Extensions.Options;

using Moq;

namespace GammonX.Server.Tests.Analysis;

public class AnalysisWorkerTests
{
    [Fact]
    public async Task AnotherServerWaitsForTheLiveGameInsteadOfReplayingIt()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var job = new GameAnalysisJob(Guid.NewGuid(), Guid.NewGuid(), "", 7, 2, 4);
        var result = new GameAnalysisPayload { GameId = job.GameId };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mars = new TaskCompletionSource<GameAnalysisPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new Mock<IMatchAnalysisClient>();
        client.Setup(service => service.GetVersionAsync(It.IsAny<CancellationToken>())).ReturnsAsync("v");
        client.Setup(service => service.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()))
            .Returns((AnalyzeGameRequestContract _, CancellationToken cancellation) =>
            {
                started.SetResult();
                return mars.Task.WaitAsync(cancellation);
            });
        using var cache = new LocalAnalysisCache();
        var settings = new BotServiceOptions();
        var options = Options.Create(settings);
        using var first = new AnalysisWorker(client.Object, cache, TimeProvider.System, options);
        using var other = new AnalysisWorker(client.Object, cache, TimeProvider.System, options);
        await first.StartAsync(token);
        try
        {
            // Act
            Assert.True(first.TryEnqueueGame(job));
            await started.Task.WaitAsync(token);
            var pending = other.Coordinator.ResolveAsync(job.MatchId, "v", [job.GameId], _ => true,
                (_, _) => throw new InvalidOperationException("Duplicate analysis"), token);
            Assert.False(pending.IsCompleted);
            mars.SetResult(result);
            var games = await pending;

            // Assert
            Assert.Same(result, Assert.Single(games));
            client.Verify(service => service.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            await first.StopAsync(token);
        }
    }

    [Fact]
    public async Task DeferredGameIsCachedWithoutPollingWhenTheQueueDrains()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        using var cache = new LocalAnalysisCache();
        var client = new Mock<IMatchAnalysisClient>();
        client.Setup(service => service.GetVersionAsync(It.IsAny<CancellationToken>())).ReturnsAsync("v");
        var jobs = Enumerable.Range(0, 33).Select(_ => new GameAnalysisJob(Guid.NewGuid(), Guid.NewGuid(), "", null, 0, 0)).ToArray();
        var results = new Queue<GameAnalysisPayload>(jobs.Select(job => new GameAnalysisPayload { GameId = job.GameId }));
        client.Setup(service => service.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(results.Dequeue);
        var settings = new BotServiceOptions();
        var options = Options.Create(settings);
        using var worker = new AnalysisWorker(client.Object, cache, TimeProvider.System, options);

        // Act
        Assert.All(jobs, job => Assert.True(worker.TryEnqueueGame(job)));
        await worker.StartAsync(token);
        try
        {
            var last = jobs[^1];
            var lookup = worker.GetGameForMatchAsync(last.MatchId, last.GameId, "v", token);
            await lookup.WaitAsync(TimeSpan.FromSeconds(5), token);

            // Assert
            Assert.Empty(results);
            var cached = await cache.GetGameAsync(last.MatchId, last.GameId, "v", token);
            Assert.Equal(last.GameId, cached?.GameId);
        }
        finally
        {
            await worker.StopAsync(token);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWaitingMatchGetsTheGameResultOrACacheMissIfTheJobFails(bool succeeds)
    {
        // Arrange
        const string version = "test-version";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var job = new GameAnalysisJob(Guid.NewGuid(), Guid.NewGuid(), string.Empty, 7, 4, 2);
        var game = new GameAnalysisPayload { GameId = job.GameId };
        var mars = new TaskCompletionSource<GameAnalysisPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new Mock<IMatchAnalysisClient>(MockBehavior.Strict);
        client.Setup(service => service.GetVersionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(version);
        client.Setup(service => service.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()))
            .Returns((AnalyzeGameRequestContract _, CancellationToken cancellationToken) => mars.Task.WaitAsync(cancellationToken));
        using var cache = new LocalAnalysisCache();
        var settings = new BotServiceOptions();
        var options = Options.Create(settings);
        using var worker = new AnalysisWorker(client.Object, cache, TimeProvider.System, options);
        await worker.StartAsync(token);

        try
        {
            // Act
            Assert.True(worker.TryEnqueueGame(job));
            var lookup = worker.GetGameForMatchAsync(job.MatchId, job.GameId, version, token);
            Assert.False(lookup.IsCompleted);
            if (succeeds)
            {
                mars.SetResult(game);
            }
            else
            {
                var failure = new AnalysisUnavailableException("Mars is busy.", TimeSpan.FromSeconds(1));
                mars.SetException(failure);
            }

            var result = await lookup;

            // Assert
            Assert.Same(succeeds ? game : null, result);
            client.Verify(service => service.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            await worker.StopAsync(token);
        }
    }
}
