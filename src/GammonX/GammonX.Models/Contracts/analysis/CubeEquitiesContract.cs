using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Provides the cubeful match winning chances of a cube decision, seen from the deciding player.
/// </summary>
[DataContract]
public sealed class CubeEquitiesContract
{
    /// <summary>
    /// Gets or sets the match winning chance when the player on roll does not double.
    /// </summary>
    [DataMember(Name = "noDouble")]
    public double NoDouble { get; set; }

    /// <summary>
    /// Gets or sets the match winning chance when the player on roll doubles and the opponent takes.
    /// </summary>
    [DataMember(Name = "doubleTake")]
    public double DoubleTake { get; set; }

    /// <summary>
    /// Gets or sets the match winning chance when the player on roll doubles and the opponent passes.
    /// </summary>
    [DataMember(Name = "doublePass")]
    public double DoublePass { get; set; }

    /// <summary>
    /// Gets or sets the match winning chance when the opponent doubles and the player takes.
    /// </summary>
    [DataMember(Name = "take")]
    public double Take { get; set; }

    /// <summary>
    /// Gets or sets the match winning chance when the opponent doubles and the player passes.
    /// </summary>
    [DataMember(Name = "pass")]
    public double Pass { get; set; }
}
