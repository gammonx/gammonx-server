using System.Security.Cryptography;
using System.Text;

using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private const int MoveParityPositionsPerModus = 1000;

    private static readonly int[][] MoveParityRolls = CreateMoveParityRolls();

    /// <summary>
    /// Writes or checks the move generation results of generated positions, to prove that an engine refactoring keeps
    /// every result and its order identical.
    /// </summary>
    /// <remarks>
    /// Seeded random games produce the positions. Each position is recorded as its board contract, followed by one line
    /// per color and roll with the unique sequences, the resolved moves of the server's move resolution and
    /// <see cref="IBoardService.CanUseAnyRoll"/> in full, and the complete sequences and the visit order of
    /// <see cref="IBoardService.ExploreLegalMoveSequences"/> as count and SHA-256 prefix, which keeps the reference small.
    /// </remarks>
    /// <param name="path">The reference file.</param>
    /// <param name="write"><c>true</c> to write the reference, <c>false</c> to compare against it.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="InvalidDataException">The check found a different result.</exception>
    public Task CheckMoveGenerationParity(string path, bool write)
    {
        var lines = ParityModi.SelectMany(MoveParityLines);
        WriteOrCheckParity("MOVEGEN_PARITY", path, write, lines);
        return Task.CompletedTask;
    }

    private IEnumerable<string> MoveParityLines(GameModus modus)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var random = new Random(8513 + (int)modus);
        var positions = 0;

        for (var game = 0; positions < MoveParityPositionsPerModus; game++)
        {
            var board = boardService.CreateBoard();
            var isWhite = game % 2 == 0;
            for (var ply = 0; ply < ParityMaxPlies && positions < MoveParityPositionsPerModus; ply++, isWhite = !isWhite)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var contractJson = JsonConvert.SerializeObject(board.ToContract(false));
                yield return $"{modus},{game},{ply},position,{contractJson}";

                foreach (var color in new[] { true, false })
                {
                    foreach (var rolls in MoveParityRolls)
                    {
                        yield return $"{modus},{game},{ply},{color},{string.Concat(rolls)},{MoveParityResults(boardService, board, color, rolls)}";
                    }
                }

                var unchanged = contractJson == JsonConvert.SerializeObject(board.ToContract(false));
                if (!unchanged)
                {
                    throw new InvalidOperationException($"Move generation changed the board ({modus}, game {game}, ply {ply}).");
                }

                positions++;
                PlayRandomMove(boardService, board, isWhite, random);
                var finished = board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount;
                if (finished)
                {
                    break;
                }
            }
        }
    }

    private string MoveParityResults(IBoardService boardService, IBoardModel board, bool isWhite, int[] rolls)
    {
        var result = new StringBuilder();

        var unique = boardService.GetUniqueLegalMoveSequences(board, isWhite, rolls, cancellationToken);
        result.Append("unique=");
        AppendSequences(result, unique);

        result.Append(",resolved=");
        AppendResolvedMoves(result, boardService, board, isWhite, rolls, unique);

        result.Append(",any=").Append(boardService.CanUseAnyRoll(board, isWhite, rolls));

        var legal = boardService.GetLegalMoveSequences(board, isWhite, rolls);
        var legalText = new StringBuilder();
        AppendSequences(legalText, legal);
        result.Append(",legal=").Append(legal.Length).Append(':').Append(ParityHash(legalText));

        var everyVisit = new RecordingVisitor(new StringBuilder(), accept: false);
        var satisfied = boardService.ExploreLegalMoveSequences(board, isWhite, rolls, ref everyVisit);
        result.Append(",explore=").Append(everyVisit.Visits).Append(':').Append(ParityHash(everyVisit.Text)).Append(':').Append(satisfied);

        // the Mars features stop at the first accepted sequence, which exercises the early exit
        var firstVisit = new RecordingVisitor(new StringBuilder(), accept: true);
        var firstSatisfied = boardService.ExploreLegalMoveSequences(board, isWhite, rolls, ref firstVisit);
        result.Append(",exploreFirst=").Append(firstVisit.Visits).Append(':').Append(firstSatisfied);

        return result.ToString();
    }

    /// <summary>
    /// Resolves the first move and the end of the leading chain of every unique sequence, like the server resolves a
    /// dragged checker.
    /// </summary>
    private static void AppendResolvedMoves(StringBuilder result, IBoardService boardService, IBoardModel board, bool isWhite, int[] rolls, MoveSequenceModel[] unique)
    {
        var requests = new List<(int From, int To)>();
        foreach (var sequence in unique)
        {
            var first = sequence.Moves[0];
            var chainEnd = first.To;
            for (var index = 1; index < sequence.Moves.Count && sequence.Moves[index].From == chainEnd; index++)
            {
                chainEnd = sequence.Moves[index].To;
            }

            AddRequest(requests, first.From, first.To);
            AddRequest(requests, first.From, chainEnd);
        }

        foreach (var (from, to) in requests)
        {
            var resolved = boardService.ResolveMoveSequence(board, isWhite, from, to, rolls);
            result.Append(from).Append('>').Append(to).Append('=');
            if (resolved == null)
            {
                result.Append("none");
            }
            else
            {
                AppendSequence(result, resolved);
            }

            result.Append('|');
        }
    }

    private static void AddRequest(List<(int From, int To)> requests, int from, int to)
    {
        var request = (from, to);
        if (!requests.Contains(request))
        {
            requests.Add(request);
        }
    }

    private void PlayRandomMove(IBoardService boardService, IBoardModel board, bool isWhite, Random random)
    {
        var die1 = random.Next(1, 7);
        var die2 = random.Next(1, 7);
        int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
        var sequences = boardService.GetUniqueLegalMoveSequences(board, isWhite, rolls, cancellationToken);
        if (sequences.Length == 0)
        {
            return;
        }

        foreach (var move in sequences[random.Next(sequences.Length)].Moves)
        {
            boardService.MoveCheckerTo(board, move.From, move.To, isWhite);
        }
    }

    private static void AppendSequences(StringBuilder result, MoveSequenceModel[] sequences)
    {
        foreach (var sequence in sequences)
        {
            AppendSequence(result, sequence);
            result.Append('|');
        }
    }

    private static void AppendSequence(StringBuilder result, MoveSequenceModel sequence)
    {
        AppendMoves(result, sequence.Moves);
        result.Append(':').AppendJoin(' ', sequence.UsedDices);
    }

    private static void AppendMoves(StringBuilder result, IReadOnlyList<MoveModel> moves)
    {
        for (var index = 0; index < moves.Count; index++)
        {
            if (index > 0)
            {
                result.Append(' ');
            }

            result.Append(moves[index].From).Append('/').Append(moves[index].To);
        }
    }

    private static string ParityHash(StringBuilder text)
    {
        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash, 0, 16);
    }

    /// <summary>
    /// Records the visited sequences in visit order and accepts either every sequence or none.
    /// </summary>
    private struct RecordingVisitor(StringBuilder text, bool accept) : IMoveSequenceVisitor
    {
        public StringBuilder Text { get; } = text;

        public int Visits { get; private set; }

        public bool Visit(IReadOnlyList<MoveModel> moves)
        {
            Visits++;
            AppendMoves(Text, moves);
            Text.Append('|');
            return accept;
        }
    }

    private static int[][] CreateMoveParityRolls()
    {
        var rolls = new List<int[]>();
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++)
            {
                int[] roll = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                rolls.Add(roll);
            }
        }

        return rolls.ToArray();
    }
}
