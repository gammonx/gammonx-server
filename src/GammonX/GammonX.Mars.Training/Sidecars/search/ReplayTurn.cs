namespace GammonX.Mars.Training.Sidecars;

/// <summary>Links one forward-view TD row to the boards of the played game.</summary>
/// <param name="Before">Position ID on roll.</param>
/// <param name="Roll">Dice for the turn.</param>
/// <param name="Id">Next-roller position ID.</param>
/// <param name="Position">Mover-relative features and prediction.</param>
/// <param name="Target">TD target from the completed game.</param>
internal sealed record ReplayTurn(string Before, int[] Roll, string Id, TrajectoryPosition Position, float[] Target);
