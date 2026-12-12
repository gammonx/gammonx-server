using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

namespace GammonX.Mars.NN.Tests.Services;

public class CubefulEquityCalculatorTests
{
    [Fact]
    public void TakePointsAreSymmetricAtAnEvenScore()
    {
        // Arrange
        const int away = 7;

        // Act
        var takePoint = CubefulEquityCalculator.CalculateTakePoint(away, away, 1);

        // Assert
        Assert.InRange(takePoint, 0.15, 0.35);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    public void LiveEquityAtDoubleMatchPointIsTheWinProbability(double winProbability)
    {
        // Arrange
        // at 1-away/1-away the next game decides the match, so the cube cannot change anything

        // Act
        var liveEquity = CubefulEquityCalculator.CalculateLiveEquity(winProbability, 1, 1, 1, CubeOwnership.Centered);

        // Assert
        Assert.Equal(winProbability, liveEquity, 10);
    }

    [Fact]
    public void OwningTheCubeIsWorthMoreThanACentredCubeAndLessWhenTheOpponentOwnsIt()
    {
        // Arrange
        const double winProbability = 0.6;

        // Act
        var player = CubefulEquityCalculator.CalculateLiveEquity(winProbability, 7, 7, 2, CubeOwnership.Player);
        var centered = CubefulEquityCalculator.CalculateLiveEquity(winProbability, 7, 7, 2, CubeOwnership.Centered);
        var opponent = CubefulEquityCalculator.CalculateLiveEquity(winProbability, 7, 7, 2, CubeOwnership.Opponent);

        // Assert
        Assert.True(player > centered);
        Assert.True(centered > opponent);
    }

    [Theory]
    [InlineData(0.99, 6, 7)]
    [InlineData(0.01, 7, 6)]
    public void LiveEquityOutsideTheCashPointsIsTheCashValue(double winProbability, int playerAway, int opponentAway)
    {
        // Arrange
        var cash = MatchEquityCalculator.GetMET(playerAway, opponentAway);

        // Act
        var liveEquity = CubefulEquityCalculator.CalculateLiveEquity(winProbability, 7, 7, 1, CubeOwnership.Centered);

        // Assert
        Assert.Equal(cash, liveEquity, 10);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(0.68)]
    [InlineData(1d)]
    public void CubefulEquityBlendsDeadAndLiveEquityByTheCubeEfficiency(double cubeEfficiency)
    {
        // Arrange
        const double deadEquity = 0.55;
        var liveEquity = CubefulEquityCalculator.CalculateLiveEquity(0.6, 5, 5, 1, CubeOwnership.Centered);

        // Act
        var cubeful = CubefulEquityCalculator.CalculateEquity(deadEquity, 0.6, 5, 5, 1, CubeOwnership.Centered, cubeEfficiency);

        // Assert
        Assert.Equal((1d - cubeEfficiency) * deadEquity + cubeEfficiency * liveEquity, cubeful, 10);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void CubeEfficiencyOutsideZeroAndOneIsRejected(double cubeEfficiency)
    {
        // Arrange
        Action calculate = () => CubefulEquityCalculator.CalculateEquity(0.5, 0.5, 5, 5, 1, CubeOwnership.Centered, cubeEfficiency);

        // Act / Assert
        Assert.Throws<ArgumentOutOfRangeException>(calculate);
    }
}
