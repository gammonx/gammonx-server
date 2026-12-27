using GammonX.Mars.NN.Analysis;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Tests.Analysis;

public class DecisionThresholdsTests
{
    [Theory]
    [InlineData(0d, DecisionClass.Best)]
    [InlineData(0.0199, DecisionClass.Good)]
    [InlineData(0.02, DecisionClass.Error)]
    [InlineData(0.0799, DecisionClass.Error)]
    [InlineData(0.08, DecisionClass.Blunder)]
    [InlineData(1.5, DecisionClass.Blunder)]
    public void LossesAreGradedAtTheDocumentedThresholds(double loss, DecisionClass expected)
    {
        // Arrange
        var thresholds = new DecisionThresholds();

        // Act
        var decisionClass = thresholds.Classify(loss);

        // Assert
        Assert.Equal(expected, decisionClass);
    }

    [Fact]
    public void ModusThresholdsReplaceTheDefaultOnlyForTheirModus()
    {
        // Arrange
        var plakoto = new DecisionThresholds { Good = 0.05, Blunder = 0.2 };
        var options = new AnalysisOptions
        {
            ModusThresholds = new Dictionary<GameModus, DecisionThresholds> { [GameModus.Plakoto] = plakoto },
        };

        // Act
        var plakotoThresholds = options.GetThresholds(GameModus.Plakoto);
        var backgammonThresholds = options.GetThresholds(GameModus.Backgammon);

        // Assert
        Assert.Same(plakoto, plakotoThresholds);
        Assert.Same(options.Thresholds, backgammonThresholds);
    }
}
