using System.Globalization;

namespace GammonX.Mars.Training.Sidecars
{
    /// <summary>
    /// Writes exploration decisions to the fixed twelve-column CSV sidecar format.
    /// </summary>
    internal static class ExplorationCsvWriter
    {
        private static readonly CultureInfo InvariantCulture = CultureInfo.InvariantCulture;

        /// <summary>
        /// Writes exploration decision rows to a sidecar writer after its header.
        /// </summary>
        /// <param name="writer">The destination text writer.</param>
        /// <param name="decisions">The decisions to serialize.</param>
        /// <remarks>
        /// Numeric values use invariant culture and high-precision round-trip formatting.
        /// Boolean values are written as <c>1</c> or <c>0</c>; nullable values are empty fields.
        /// </remarks>
        internal static void WriteDecisions(TextWriter writer, IEnumerable<ExplorationDecision> decisions)
        {
            foreach (var decision in decisions)
            {
                writer.Write(decision.GameId.ToString("D"));
                writer.Write(',');
                writer.Write(decision.Modus.ToString());
                writer.Write(',');
                writer.Write(decision.TurnIndex.ToString(InvariantCulture));
                writer.Write(',');
                writer.Write(decision.EarlyPhase ? "1" : "0");
                writer.Write(',');
                writer.Write(decision.AgainstBot ? "1" : "0");
                writer.Write(',');
                writer.Write(decision.CandidateCount.ToString(InvariantCulture));
                writer.Write(',');
                writer.Write(decision.BestScore.ToString("G17", InvariantCulture));
                writer.Write(',');
                writer.Write(decision.SecondBestScore?.ToString("G17", InvariantCulture));
                writer.Write(',');
                writer.Write(decision.ScoreGap?.ToString("G17", InvariantCulture));
                writer.Write(',');
                writer.Write(decision.Choice.ToString());
                writer.Write(',');
                writer.Write(decision.SelectedRank?.ToString(InvariantCulture));
                writer.Write(',');
                writer.Write(decision.SelectedScore.ToString("G17", InvariantCulture));
                writer.WriteLine();
            }
        }
    }
}
