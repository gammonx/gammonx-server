using System.Globalization;

namespace GammonX.Mars.Training.Sidecars;

internal static class SelectiveTwoPlySearchCsvWriter
{
    private static readonly CultureInfo InvariantCulture = CultureInfo.InvariantCulture;

    internal static void WriteDecisions(TextWriter writer, IEnumerable<SelectiveTwoPlySearchDecision> decisions)
    {
        foreach (var decision in decisions)
        {
            writer.Write(decision.GameId.ToString("D"));
            writer.Write(',');
            writer.Write(decision.Modus.ToString());
            writer.Write(',');
            writer.Write(decision.TurnIndex.ToString(InvariantCulture));
            writer.Write(',');
            writer.Write(decision.AgainstBot ? "1" : "0");
            writer.Write(',');
            writer.Write(decision.CandidateCount.ToString(InvariantCulture));
            writer.Write(',');
            writer.Write(decision.EvaluatedCandidateCount.ToString(InvariantCulture));
            writer.Write(',');
            writer.Write(decision.SelectiveCandidateLimit?.ToString(InvariantCulture));
            writer.Write(',');
            writer.Write(decision.OnePlyBestScore.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.OnePlySecondBestScore?.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.OnePlyScoreGap?.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.Reason.ToString());
            writer.Write(',');
            writer.Write(decision.TwoPlyBestScore?.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.TwoPlySecondBestScore?.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.TwoPlyScoreGap?.ToString("G17", InvariantCulture));
            writer.Write(',');
            writer.Write(decision.BestMoveChanged switch
            {
                true => "1",
                false => "0",
                null => string.Empty
            });
            writer.Write(',');
            writer.Write(decision.TwoPlyBestOnePlyRank?.ToString(InvariantCulture));
            writer.WriteLine();
        }
    }
}
