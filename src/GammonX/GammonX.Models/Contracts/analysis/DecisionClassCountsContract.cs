using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Counts the analysed decisions of a player per <see cref="DecisionClass"/>.
/// </summary>
[DataContract]
public sealed class DecisionClassCountsContract
{
    /// <summary>
    /// Gets or sets the number of brilliant decisions.
    /// </summary>
    [DataMember(Name = "brilliant")]
    public int Brilliant { get; set; }

    /// <summary>
    /// Gets or sets the number of best decisions.
    /// </summary>
    [DataMember(Name = "best")]
    public int Best { get; set; }

    /// <summary>
    /// Gets or sets the number of good decisions.
    /// </summary>
    [DataMember(Name = "good")]
    public int Good { get; set; }

    /// <summary>
    /// Gets or sets the number of errors.
    /// </summary>
    [DataMember(Name = "error")]
    public int Error { get; set; }

    /// <summary>
    /// Gets or sets the number of blunders.
    /// </summary>
    [DataMember(Name = "blunder")]
    public int Blunder { get; set; }

    /// <summary>
    /// Gets the total number of counted decisions.
    /// </summary>
    [DataMember(Name = "total")]
    public int Total => Brilliant + Best + Good + Error + Blunder;

    /// <summary>
    /// Counts one decision of the given class.
    /// </summary>
    /// <param name="decisionClass">The class of the decision.</param>
    public void Add(DecisionClass decisionClass)
    {
        switch (decisionClass)
        {
            case DecisionClass.Brilliant:
                Brilliant++;
                break;
            case DecisionClass.Best:
                Best++;
                break;
            case DecisionClass.Good:
                Good++;
                break;
            case DecisionClass.Error:
                Error++;
                break;
            case DecisionClass.Blunder:
                Blunder++;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(decisionClass), decisionClass, "Unknown decision class.");
        }
    }

    /// <summary>
    /// Adds the counts of several summaries.
    /// </summary>
    /// <param name="counts">The counts to add.</param>
    /// <returns>The summed counts.</returns>
    public static DecisionClassCountsContract Combine(IEnumerable<DecisionClassCountsContract> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        var combined = new DecisionClassCountsContract();
        foreach (var count in counts)
        {
            combined.Brilliant += count.Brilliant;
            combined.Best += count.Best;
            combined.Good += count.Good;
            combined.Error += count.Error;
            combined.Blunder += count.Blunder;
        }

        return combined;
    }
}
