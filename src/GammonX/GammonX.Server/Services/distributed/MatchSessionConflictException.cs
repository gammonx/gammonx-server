namespace GammonX.Server.Services;

/// <summary>
/// Thrown when committing a distributed match session loses a revision race against another writer,
/// for example a command handled by another game server.
/// </summary>
/// <param name="beforeFirstCommit">
/// <c>true</c> if the failing lease had not committed anything yet, so the command made no durable change.
/// </param>
internal sealed class MatchSessionConflictException(bool beforeFirstCommit)
    : InvalidOperationException("Failed to commit the match session because it was changed concurrently.")
{
    /// <summary>
    /// Gets a value indicating whether the conflict happened before the lease's first successful commit.
    /// Only then can the command be repeated with a fresh lease without applying anything twice.
    /// </summary>
    public bool BeforeFirstCommit { get; } = beforeFirstCommit;
}
