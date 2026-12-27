namespace GammonX.Server.Analysis;

/// <summary>
/// Represents a transient failure of an analysis: the Mars server is busy, unreachable or too slow.
/// </summary>
public sealed class AnalysisUnavailableException : Exception
{
    /// <summary>
    /// Gets how long the caller should wait before asking again.
    /// </summary>
    public TimeSpan RetryAfter { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="AnalysisUnavailableException"/> class.
    /// </summary>
    /// <param name="message">The reason of the failure.</param>
    /// <param name="retryAfter">How long the caller should wait before asking again.</param>
    /// <param name="innerException">The failure that caused it, if any.</param>
    public AnalysisUnavailableException(string message, TimeSpan retryAfter, Exception? innerException = null)
        : base(message, innerException)
    {
        RetryAfter = retryAfter;
    }
}
