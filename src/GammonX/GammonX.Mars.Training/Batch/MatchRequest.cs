using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Tournament;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Batch;

/// <summary>Specifies a fixed match independent of a training run.</summary>
/// <param name="Challenger">Challenger weights.</param>
/// <param name="Opponent">Other weights or wildbg.</param>
/// <param name="Depth">Common Mars evaluation depth.</param>
/// <param name="Games">Predeclared game count.</param>
/// <param name="Seed">Independent model match seed.</param>
/// <param name="Image">Verified running WildBG image ID when applicable.</param>
internal sealed record MatchRequest(string Challenger, string Opponent, BotLevel Depth, int Games, int Seed, string? Image)
{
    /// <summary>Reads match arguments and requires an image identity for service games.</summary>
    /// <param name="args">Arguments after the stage.</param>
    /// <returns>The requested fixed match.</returns>
    internal static MatchRequest Parse(string[] args)
    {
        if (args is not ["--challenger", var a, "--opponent", var b, "--depth", var level,
            "--games", var total, "--seed", var seed] || level is not ("Hard" or "Expert") ||
            !int.TryParse(total, out int games) || games < 100 || !int.TryParse(seed, out int stream))
        {
            throw new ArgumentException("Expected --challenger PATH --opponent PATH|wildbg --depth Hard|Expert --games N --seed N.");
        }

        string? image = null;
        if (b == "wildbg")
        {
            image = Environment.GetEnvironmentVariable("MARS_WILDBG_IMAGE");
            if (image == null || !image.StartsWith("sha256:", StringComparison.Ordinal) || image.Length != 71 ||
                !image[7..].All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Verify the running WildBG service image before playing.");
            }
        }

        return new MatchRequest(Path.GetFullPath(a), b == "wildbg" ? b : Path.GetFullPath(b),
            Enum.Parse<BotLevel>(level), games, stream, image);
    }

    /// <summary>Checks model identities before resuming or reporting a prior result.</summary>
    /// <param name="directory">Isolated match directory.</param>
    internal void Bind(string directory)
    {
        var identity = new
        {
            request = this,
            a = BatchFiles.Digest(Challenger),
            aMetadata = BatchFiles.Digest(NetModelMetadata.GetPath(Challenger)),
            b = Image ?? BatchFiles.Digest(Opponent),
            bMetadata = Image == null ? BatchFiles.Digest(NetModelMetadata.GetPath(Opponent)) : null
        };
        BatchFiles.Pin(directory, "identity.json", identity);
    }

    /// <summary>Runs the fixed schedule on CPU with reproducible model-match dice.</summary>
    /// <param name="directory">Isolated output directory.</param>
    /// <param name="token">Cancels evaluation.</param>
    /// <returns>The scored match or a duplicate-weight skip.</returns>
    internal async Task<object> RunAsync(string directory, CancellationToken token)
    {
        string opponent = Image ?? BatchFiles.Digest(Opponent);
        if (BatchFiles.Digest(Challenger) == opponent)
        {
            return new { skipped = "identical weights", opponent };
        }

        const GameModus mode = GameModus.Backgammon;
        using var first = TorchSharpEvalServiceFactory.Create(mode, Challenger, TorchSharp.torch.CPU, 128);
        using var second = Image == null ? TorchSharpEvalServiceFactory.Create(mode, Opponent, TorchSharp.torch.CPU, 128) : null;
        await first.StartAsync(token);
        try
        {
            if (second != null)
            {
                await second.StartAsync(token);
            }

            var a = new TournamentEntry(Challenger, Depth, true, first);
            var b = second == null ? null : new TournamentEntry(Opponent, Depth, false, second);
            return await ScheduledMatch.RunAsync(Path.Combine(directory, "games"), a, b, opponent, Games, Seed, token);
        }
        finally
        {
            await first.StopAsync(CancellationToken.None);
            if (second != null)
            {
                await second.StopAsync(CancellationToken.None);
            }
        }
    }
}
