using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Models;

/// <summary>
/// Represents the evaluated doubling cube decisions of a pre-roll position and the match winning chances (MWC) they
/// are based on.
/// </summary>
/// <remarks>
/// The match winning chances (MWC) approximate cubeful equities (<see cref="Services.CubefulEquityCalculator"/>): the
/// cubeless outcome probabilities are valued with the match equity table and blended with a fully live cube, so the
/// cube ownership a double hands over has a price. A pass value is exact.
/// </remarks>
public sealed class CubeEvalResultModel
{
    /// <summary>
    /// Gets the recommended action of the player when the player is on roll: <see cref="CubeAction.NoDouble"/>,
    /// <see cref="CubeAction.Double"/> or <see cref="CubeAction.TooGood"/>.
    /// </summary>
    public required CubeAction ShouldOffer { get; init; }

    /// <summary>
    /// Gets the recommended response of the player to a double offered by the opponent on roll:
    /// <see cref="CubeAction.Take"/> or <see cref="CubeAction.Pass"/>.
    /// </summary>
    public required CubeAction ShouldTake { get; init; }

    /// <summary>
    /// Gets the player's match winning chance when the player is on roll and does not double.
    /// </summary>
    public required double NoDouble { get; init; }

    /// <summary>
    /// Gets the player's match winning chance when the player is on roll, doubles and the opponent takes.
    /// </summary>
    public required double DoubleTake { get; init; }

    /// <summary>
    /// Gets the player's match winning chance when the player is on roll, doubles and the opponent passes.
    /// </summary>
    public required double DoublePass { get; init; }

    /// <summary>
    /// Gets the player's match winning chance when the opponent on roll doubles and the player takes.
    /// </summary>
    public required double Take { get; init; }

    /// <summary>
    /// Gets the player's match winning chance when the opponent on roll doubles and the player passes.
    /// </summary>
    public required double Pass { get; init; }
}
