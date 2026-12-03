namespace GammonX.Models.Contracts;

/// <summary>
/// Operations under the session cache API.
/// </summary>
public static class SessionCommands
{
    /// <summary>Read operation.</summary>
    public const string Read = "read";

    /// <summary>Commit operation.</summary>
    public const string Commit = "commit";

    /// <summary>Remove operation.</summary>
    public const string Remove = "remove";

    /// <summary>Player operation.</summary>
    public const string Player = "player";

    /// <summary>Count operation.</summary>
    public const string Count = "count";

    /// <summary>WriteHistory operation.</summary>
    public const string WriteHistory = "write-history";

    /// <summary>ReadHistory operation.</summary>
    public const string ReadHistory = "read-history";

    /// <summary>Gets the registered session operations.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly([Read, Commit, Remove, Player, Count, WriteHistory, ReadHistory]);
}
