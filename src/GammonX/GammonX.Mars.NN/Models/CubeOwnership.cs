namespace GammonX.Mars.NN.Models;

/// <summary>
/// Describes who may double next, seen from the evaluated player.
/// </summary>
public enum CubeOwnership
{
    /// <summary>
    /// The cube is in the middle; both players may double.
    /// </summary>
    Centered = 0,

    /// <summary>
    /// The player owns the cube and may redouble.
    /// </summary>
    Player = 1,

    /// <summary>
    /// The opponent owns the cube and may redouble.
    /// </summary>
    Opponent = 2,
}
