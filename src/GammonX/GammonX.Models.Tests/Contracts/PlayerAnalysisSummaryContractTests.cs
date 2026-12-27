using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Models.Tests.Contracts;

public class PlayerAnalysisSummaryContractTests
{
    private static readonly Guid PlayerId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void ErrorRatesAreMilliEquityPerCountedDecision()
    {
        // Arrange
        var summary = CreateSummary(checkerLoss: 0.3, cubeLoss: 0.1, checkerDecisions: 3, cubeDecisions: 1);

        // Act
        var errorRate = summary.ErrorRate;
        var checkerErrorRate = summary.CheckerErrorRate;
        var cubeErrorRate = summary.CubeErrorRate;

        // Assert
        Assert.Equal(100d, errorRate, 10);
        Assert.Equal(100d, checkerErrorRate, 10);
        Assert.Equal(100d, cubeErrorRate, 10);
    }

    [Fact]
    public void ErrorRateIsZeroWithoutDecisions()
    {
        // Arrange
        var summary = new PlayerAnalysisSummaryContract { PlayerId = PlayerId };

        // Act
        var errorRate = summary.ErrorRate;

        // Assert
        Assert.Equal(0d, errorRate);
    }

    [Theory]
    [InlineData(0.2, 0.2, 50d)]
    [InlineData(0.3, 0.1, 70d)]
    [InlineData(0.5, 0d, 100d)]
    [InlineData(0.9, 0d, 100d)]
    [InlineData(0d, 0.9, 0d)]
    public void LuckFactorMapsNetLuckToPercent(double luck, double opponentLuck, double expected)
    {
        // Arrange
        var summary = new PlayerAnalysisSummaryContract { PlayerId = PlayerId, Luck = luck, OpponentLuck = opponentLuck };

        // Act
        var luckFactor = summary.LuckFactor;

        // Assert
        Assert.Equal(expected, luckFactor, 10);
    }

    [Fact]
    public void CombineAddsTheGamesOfOnePlayer()
    {
        // Arrange
        var first = CreateSummary(checkerLoss: 0.1, cubeLoss: 0d, checkerDecisions: 2, cubeDecisions: 0);
        var second = CreateSummary(checkerLoss: 0.2, cubeLoss: 0.05, checkerDecisions: 1, cubeDecisions: 1);
        first.Luck = 0.1;
        second.Luck = -0.05;

        // Act
        var combined = PlayerAnalysisSummaryContract.Combine([first, second]);

        // Assert
        Assert.Equal(PlayerId, combined.PlayerId);
        Assert.Equal(3, combined.Checker.Total);
        Assert.Equal(1, combined.Cube.Total);
        Assert.Equal(0.35, combined.EquityLoss, 10);
        Assert.Equal(0.05, combined.Luck, 10);
        Assert.Null(combined.MwcLoss);
    }

    [Fact]
    public void CombineRejectsSummariesOfDifferentPlayers()
    {
        // Arrange
        var first = CreateSummary(checkerLoss: 0.1, cubeLoss: 0d, checkerDecisions: 1, cubeDecisions: 0);
        var other = new PlayerAnalysisSummaryContract { PlayerId = Guid.NewGuid() };

        // Act
        var combine = () => PlayerAnalysisSummaryContract.Combine([first, other]);

        // Assert
        Assert.Throws<ArgumentException>(combine);
    }

    private static PlayerAnalysisSummaryContract CreateSummary(double checkerLoss, double cubeLoss, int checkerDecisions, int cubeDecisions)
    {
        var summary = new PlayerAnalysisSummaryContract
        {
            PlayerId = PlayerId,
            CheckerEquityLoss = checkerLoss,
            CubeEquityLoss = cubeLoss,
        };

        for (var index = 0; index < checkerDecisions; index++)
        {
            summary.Checker.Add(DecisionClass.Good);
        }

        for (var index = 0; index < cubeDecisions; index++)
        {
            summary.Cube.Add(DecisionClass.Error);
        }

        return summary;
    }
}
