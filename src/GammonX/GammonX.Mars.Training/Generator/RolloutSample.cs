using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Features;
using GammonX.Mars.NN.Services;

using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

internal sealed record RolloutSnapshot(
    int GameId, 
    string PositionId, 
    bool MoverIsWhite, 
    bool NextIsWhite,
    int CompletedTurns, 
    bool IsRace, 
    float[] Features, 
    float[] RawPrediction);

internal sealed record RolloutSample(
    string Checkpoint, 
    string CheckpointSha256, 
    string MetadataSha256,
    string ProgramRevision, 
    Guid BuildId, 
    [property: System.Text.Json.Serialization.JsonRequired] int Seed,
    string CapturePolicy, 
    string BaselinePolicy,
    RolloutSnapshot[] Positions, int ContactCount = 50, int RaceCount = 50)
{
    internal const string Search = "Backgammon cubeless, greedy full 2-ply, both players";
    
    internal const string Baseline = "raw 1-ply, original mover";
    
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    internal static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static async Task<RolloutSample> CaptureAsync(
        string checkpoint, 
        string checkpointHash,
        string metadataHash, 
        INeuralEvalService net, 
        int seed, 
        int workers, 
        Action<string> progress, int contactCount, int raceCount, IEnumerable<string> excludedIds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
        
        var model = new SelfPlayEntry(net, BotLevel.Expert);
        ArgumentOutOfRangeException.ThrowIfNegative(contactCount);
        ArgumentOutOfRangeException.ThrowIfNegative(raceCount);
        int total = checked(contactCount + raceCount);
        ArgumentOutOfRangeException.ThrowIfZero(total);
        var positions = new RolloutSnapshot?[total];
        var ids = new HashSet<string>(excludedIds, StringComparer.Ordinal);
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var openingId = PositionId.Encode(boardService.CreateBoard(), true);
        
        for (int attempt = 0; positions.Any(p => p == null); attempt++)
        {
            int[] slots = Enumerable.Range(0, positions.Length).Where(i => positions[i] == null).ToArray();
            var candidates = new RolloutSnapshot?[positions.Length];
            var options = new ParallelOptions { MaxDegreeOfParallelism = workers };
            
            await Parallel.ForEachAsync(slots, options, async (slot, token) =>
            {
                int gameId = checked(attempt * positions.Length + slot);
                var dice = new RolloutDice(seed, openingId, gameId);
                var sampler = new RolloutDice(~seed, openingId, gameId);
                var raceFeature = new RaceFeature();
                var evaluation = FeatureEvalServiceFactory.Create(GameModus.Backgammon, net);
                bool wantRace = slot >= contactCount;
                bool whiteStarts = dice.Roll(1, 2)[0] == 1;
                int seen = 0;
                RolloutSnapshot? chosen = null;

                await SelfPlayRunner.PlayCaptureGameAsync(model, dice, whiteStarts, (board, mover, turn) =>
                {
                    if (raceFeature.Eval(board, mover) != wantRace)
                    {
                        return;
                    }
                    // Reservoir of size one: each eligible turn in this game has equal probability.
                    seen++;
                    if (seen > 1 && sampler.Roll(1, seen)[0] != 1)
                    {
                        return;
                    }
                    var features = Extract(net, evaluation, board, mover, turn);
                    chosen = new RolloutSnapshot(gameId, PositionId.Encode(board, !mover), mover, !mover, turn, wantRace, features, []);
                });

                if (chosen != null)
                {
                    var prediction = await net.PredictBatchAsync([chosen.Features], token);
                    candidates[slot] = chosen with { RawPrediction = prediction.Single() };
                }
                
                progress($"Game {gameId} finished ({seen} eligible turns).");
            });

            // Resolve duplicate positions in slot order, independent of worker scheduling.
            foreach (int slot in slots)
            {
                if (candidates[slot] is { } candidate && ids.Add(candidate.PositionId))
                {
                    positions[slot] = candidate;
                }
            }
        }

        var assembly = typeof(RolloutSample).Assembly;
        var revision = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        
        return new RolloutSample(
            Path.GetFileName(checkpoint), 
            checkpointHash, 
            metadataHash, 
            revision,
            assembly.ManifestModule.ModuleVersionId, 
            seed, 
            Search, 
            Baseline, 
            positions.Select(p => p!).ToArray(), contactCount, raceCount);
    }

    internal async Task SaveVerifiedAsync(string path, INeuralEvalService net)
    {
        // Only publish the exact bytes that passed reload verification. Never replace a frozen sample.
        string temp = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, this, Json);
            }
            await LoadVerifiedAsync(temp, CheckpointSha256, MetadataSha256, net);
            File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal static async Task<RolloutSample> LoadVerifiedAsync(string path, string hash, string metadataHash, INeuralEvalService net)
    {
        await using var stream = File.OpenRead(path);
        RolloutSample sample;
        try
        {
            sample = await JsonSerializer.DeserializeAsync<RolloutSample>(stream, Json) ?? throw new InvalidDataException("Empty sample.");
        }
        catch (JsonException)
        {
            // The fixed 50/50 schema used a qualified seed name and had no quota fields.
            stream.Position = 0;
            if (await System.Text.Json.Nodes.JsonNode.ParseAsync(stream) is not System.Text.Json.Nodes.JsonObject legacy ||
                legacy.ContainsKey(nameof(Seed)) || legacy.ContainsKey(nameof(ContactCount)) || legacy.ContainsKey(nameof(RaceCount)))
            {
                throw;
            }
            var seeds = legacy.Where(p => p.Key.EndsWith(nameof(Seed), StringComparison.Ordinal)).ToArray();
            if (seeds.Length != 1 || seeds[0].Value is not System.Text.Json.Nodes.JsonValue value || !value.TryGetValue<int>(out int seed))
            {
                throw;
            }
            legacy[nameof(Seed)] = seed;
            sample = legacy.Deserialize<RolloutSample>(Json) ?? throw new InvalidDataException("Empty sample.");
        }
        var positions = sample.Positions;
        
        if (sample.CheckpointSha256 != hash || sample.MetadataSha256 != metadataHash ||
            sample.CapturePolicy != Search || sample.BaselinePolicy != Baseline ||
            positions == null || positions.Length == 0 || sample.ContactCount < 0 || sample.RaceCount < 0 || positions.Length != (long)sample.ContactCount + sample.RaceCount || positions.Any(p => p is null) ||
            positions.Count(p => p.IsRace) != sample.RaceCount ||
            positions.Select(p => p.GameId).Distinct().Count() != positions.Length ||
            positions.Select(p => p.PositionId).Distinct().Count() != positions.Length)
        {
            throw new InvalidDataException("Sample checkpoint, settings, phase quotas or identities are invalid.");
        }

        var evaluation = FeatureEvalServiceFactory.Create(GameModus.Backgammon, net);
        var race = new RaceFeature();
        
        foreach (var p in positions)
        {
            var board = PositionId.Decode(p.PositionId, p.NextIsWhite);
            if (p.GameId < 0 || p.MoverIsWhite == p.NextIsWhite || p.CompletedTurns is < 1 or > 250 ||
                board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount ||
                race.Eval(board, p.MoverIsWhite) != p.IsRace)
            {
                throw new InvalidDataException($"Invalid snapshot in game {p.GameId}.");
            }
            var features = Extract(net, evaluation, board, p.MoverIsWhite, p.CompletedTurns);
            var prediction = await net.PredictBatchAsync([features], CancellationToken.None);
            CheckValues(p.Features, features, 216, 0f, p.GameId);
            CheckValues(p.RawPrediction, prediction.Single(), 5, 1e-5f, p.GameId);
        }
        
        return sample;
    }

    private static float[] Extract(INeuralEvalService net, IFeatureEvalService evaluation, IBoardModel board, bool mover, int turn)
    {
        var options = new FeatureEvalOptions { BoardContract = board.ToContract(false), IsWhite = mover, TurnNumber = turn };
        var normalized = evaluation.EvalPositionForTraining(options);
        return net.ExtractFeatures(normalized, board, mover);
    }

    private static void CheckValues(float[] saved, float[] current, int width, float tolerance, int gameId)
    {
        if (saved == null || saved.Length != width || current.Length != width ||
            saved.Where((v, i) => !float.IsFinite(v) || !float.IsFinite(current[i]) || Math.Abs(v - current[i]) > tolerance).Any())
        {
            throw new InvalidDataException($"Failed to reproduce the {width} values for game {gameId}.");
        }
    }
}
