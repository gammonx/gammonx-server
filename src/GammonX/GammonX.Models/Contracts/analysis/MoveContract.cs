using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents one checker step with engine board indices.
/// </summary>
[DataContract]
public sealed class MoveContract
{
    /// <summary>
    /// Gets or sets the start position.
    /// </summary>
    [DataMember(Name = "from")]
    public int From { get; set; }

    /// <summary>
    /// Gets or sets the target position.
    /// </summary>
    [DataMember(Name = "to")]
    public int To { get; set; }
}
