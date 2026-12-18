using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the analysis version the Mars server currently grades with.
/// </summary>
[DataContract]
public sealed class AnalysisVersionPayload : ResponsePayload
{
    /// <summary>
    /// Gets or sets the versions of all game modi, ordered by game modus and joined with <c>;</c>. It changes whenever
    /// a net, the reference depth or the thresholds change, so it keys cached analyses.
    /// </summary>
    [DataMember(Name = "version")]
    public string Version { get; set; } = string.Empty;
}
