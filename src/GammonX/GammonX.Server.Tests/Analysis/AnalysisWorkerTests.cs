using GammonX.Models.Contracts;

using GammonX.Server.Analysis;

using Moq;

namespace GammonX.Server.Tests.Analysis;

public class AnalysisWorkerTests
{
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
        using var worker = new AnalysisWorker(client.Object, cache, TimeProvider.System);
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
