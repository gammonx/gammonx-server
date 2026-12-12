using System.Text.Json;
using GammonX.Engine.Extensions;
using GammonX.Engine.Services;
using GammonX.Mars.NN.Features;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Generator;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using Moq;

namespace GammonX.Mars.Training.Tests.Generator;

public sealed class RolloutSampleTests
{
    [Theory]
    [InlineData("legacy seed schema")]
    [InlineData("contact only")]
    [InlineData("feature")]
    [InlineData("baseline")]
    [InlineData("phase")]
    [InlineData("duplicate game")]
    [InlineData("same color")]
    [InlineData("checkpoint")]
    public async Task ReloadValidatesSampleSchemaQuotasAndContents(string change)
    {
        var net = new Mock<INeuralEvalService>();
        var extractor = new DefaultFeatureVectorExtractor();
        net.Setup(n => n.ExtractFeatures(It.IsAny<GammonX.Mars.NN.Models.NormalizedEvalResultModel>(),
            It.IsAny<GammonX.Engine.Models.IBoardModel>(), It.IsAny<bool>()))
            .Returns((GammonX.Mars.NN.Models.NormalizedEvalResultModel m, GammonX.Engine.Models.IBoardModel b, bool w) => extractor.Extract(m, b, w));
        net.Setup(n => n.PredictBatchAsync(It.IsAny<float[][]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new[] { 0.6f, 0.2f, 0.1f, 0.15f, 0.05f } });

        var positions = CreateSnapshots(net.Object, extractor);
        var sample = new RolloutSample("test.dat", "weights", "meta", "rev", Guid.NewGuid(), 14,
            RolloutSample.Search, RolloutSample.Baseline, positions);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            await sample.SaveVerifiedAsync(path, net.Object);
            var first = positions[0];
            switch (change)
            {
                case "legacy seed schema":
                    var legacy = JsonSerializer.SerializeToNode(sample)!.AsObject();
                    legacy.Remove(nameof(sample.Seed));
                    legacy.Remove(nameof(sample.ContactCount));
                    legacy.Remove(nameof(sample.RaceCount));
                    legacy["CaptureSeed"] = sample.Seed;
                    await File.WriteAllTextAsync(path, legacy.ToJsonString(), TestContext.Current.CancellationToken);
                    var restored = await RolloutSample.LoadVerifiedAsync(path, "weights", "meta", net.Object);
                    Assert.Equal(sample.Seed, restored.Seed);
                    Assert.Equal(100, restored.Positions.Length);
                    return;
                case "contact only":
                    var subset = sample with { ContactCount = 3, RaceCount = 0, Positions = positions.Where(p => !p.IsRace).Take(3).ToArray() };
                    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(subset), TestContext.Current.CancellationToken);
                    var contact = await RolloutSample.LoadVerifiedAsync(path, "weights", "meta", net.Object);
                    Assert.Equal(3, contact.Positions.Length);
                    Assert.All(contact.Positions, p => Assert.False(p.IsRace));
                    return;
                case "feature": first.Features[0] += 1; break;
                case "baseline": first.RawPrediction[0] = 0.7f; break;
                case "phase": positions[0] = first with { IsRace = !first.IsRace }; break;
                case "duplicate game": positions[0] = first with { GameId = positions[1].GameId }; break;
                case "same color": positions[0] = first with { NextIsWhite = first.MoverIsWhite }; break;
                case "checkpoint": sample = sample with { CheckpointSha256 = "other" }; break;
            }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(sample), TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                RolloutSample.LoadVerifiedAsync(path, "weights", "meta", net.Object));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static RolloutSnapshot[] CreateSnapshots(INeuralEvalService net, DefaultFeatureVectorExtractor extractor)
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var eval = FeatureEvalServiceFactory.Create(GameModus.Backgammon, net);
        var race = new RaceFeature();
        var positions = new List<RolloutSnapshot>();
        var phaseCounts = new int[2];
        for (int white = 0; white < 24; white++)
        {
            for (int black = 0; black < 24; black++)
            {
                if (white == black)
                {
                    continue;
                }
                var contract = new BoardModelContract { Fields = new int[24], BearOffCountWhite = 14, BearOffCountBlack = 14 };
                contract.Fields[white] = -1;
                contract.Fields[black] = 1;
                var board = boardService.CreateBoard(contract);
                bool isRace = race.Eval(board, true);
                int phase = isRace ? 1 : 0;
                if (phaseCounts[phase] == 50)
                {
                    continue;
                }
                phaseCounts[phase]++;
                var normalized = eval.EvalPositionForTraining(new FeatureEvalOptions
                    { BoardContract = board.ToContract(false), IsWhite = true, TurnNumber = 23 });
                positions.Add(new RolloutSnapshot(positions.Count, PositionId.Encode(board, false), true, false,
                    23, isRace, extractor.Extract(normalized, board, true), [0.6f, 0.2f, 0.1f, 0.15f, 0.05f]));
            }
        }
        return positions.ToArray();
    }
}
