using System.Globalization;
using System.Text;

using GammonX.Engine.Extensions;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Services;

using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private const int ParityPositionsPerModus = 2000;

    /// <summary>
    /// Writes or checks the feature model and feature vector of generated positions, to prove that a feature refactoring
    /// keeps every value bit-identical.
    /// </summary>
    /// <remarks>
    /// Seeded random games produce the positions; each position is recorded from both perspectives. The eval model is
    /// stored as round-trip JSON and the feature vector as the bit patterns of its floats.
    /// </remarks>
    /// <param name="path">The reference file.</param>
    /// <param name="write"><c>true</c> to write the reference, <c>false</c> to compare against it.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="InvalidDataException">The check found a different value.</exception>
    public Task CheckFeatureParity(string path, bool write)
    {
        var lines = ParityModi.SelectMany(ParityLines);
        WriteOrCheckParity("FEATURE_PARITY", path, write, lines);
        return Task.CompletedTask;
    }

    private IEnumerable<string> ParityLines(GameModus modus)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var evalService = FeatureEvalServiceFactory.Create(modus, null!);
        var extractor = FeatureVectorExtractorFactory.Create(modus);
        var random = new Random(4711 + (int)modus);
        var positions = 0;

        for (var game = 0; positions < ParityPositionsPerModus; game++)
        {
            var board = boardService.CreateBoard();
            var isWhite = game % 2 == 0;
            for (var ply = 0; ply < ParityMaxPlies && positions < ParityPositionsPerModus; ply++, isWhite = !isWhite)
            {
                var die1 = random.Next(1, 7);
                var die2 = random.Next(1, 7);
                int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                var sequences = boardService.GetUniqueLegalMoveSequences(board, isWhite, rolls, cancellationToken);
                if (sequences.Length > 0)
                {
                    foreach (var move in sequences[random.Next(sequences.Length)].Moves)
                    {
                        boardService.MoveCheckerTo(board, move.From, move.To, isWhite);
                    }
                }

                var contract = board.ToContract(false);
                var contractJson = JsonConvert.SerializeObject(contract);
                foreach (var perspective in new[] { true, false })
                {
                    var model = evalService.EvalPositionForTraining(new FeatureEvalOptions
                    {
                        BoardContract = contract,
                        IsWhite = perspective,
                        TurnNumber = ply,
                    });
                    var position = boardService.CreateBoard(contract);
                    var vector = extractor.Extract(model, position, perspective);
                    var bits = new StringBuilder(vector.Length * 8);
                    foreach (var value in vector)
                    {
                        bits.Append(BitConverter.SingleToInt32Bits(value).ToString("X8", CultureInfo.InvariantCulture));
                    }

                    yield return $"{modus},{game},{ply},{perspective},{contractJson},{JsonConvert.SerializeObject(model)},{bits}";
                }

                positions++;
                var finished = board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount;
                if (finished)
                {
                    break;
                }
            }
        }
    }
}
