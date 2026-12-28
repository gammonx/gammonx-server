using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

using GammonX.Engine.Services;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Sidecars;
using GammonX.Mars.Training.Validation;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

/// <summary>Seals one contiguous range of captured games.</summary>
/// <param name="Schema">Decision schema version.</param>
/// <param name="FirstGame">Zero-based first game ordinal.</param>
/// <param name="Games">Number of games.</param>
/// <param name="Rows">Number of turns including forced moves and passes.</param>
/// <param name="Eligible">Turns with multiple afterstates.</param>
/// <param name="Digest">SHA-256 of the compressed payload.</param>
/// <param name="Seconds">Generation and export time in seconds.</param>
/// <param name="ExportSeconds">Seconds spent serializing decisions.</param>
internal sealed record SearchShard(int Schema, int FirstGame, int Games, int Rows, long Eligible,
    string Digest, double Seconds, double ExportSeconds);

/// <summary>Captures search decisions in game order and resumes from verified shards.</summary>
/// <param name="plan">Validated search settings.</param>
/// <param name="directory">Stage output directory.</param>
/// <param name="smoke">Whether to use the short independent verification stream.</param>
/// <param name="consume">Optional dataset consumer for each verified eligible turn.</param>
/// <param name="complete">Stops dataset capture once the requested quota is satisfied.</param>
internal sealed class SearchCapture(SearchBatchPlan plan, string directory, bool smoke,
    Action<SearchDecision>? consume = null, Func<bool>? complete = null)
{
    private readonly SearchPilotStats _stats = new(plan.Search);
    private readonly int _seed = smoke ? ~plan.Seeds.Pilot : plan.Seeds.Pilot;
    private readonly string _opening = PositionId.Encode(BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(), true);
    private long _processed;
    private long _bytes;
    private long _extra;
    private int _games;
    private double _seconds;
    private double _export;
    private double _validate;
    private double _sampleFull;
    private double _sampleSelective;
    private int _sampleGames;

    /// <summary>Generates missing shards and replays a sample before reporting results.</summary>
    /// <param name="model">Frozen weights path.</param>
    /// <param name="first">Started evaluator owned by the caller.</param>
    /// <param name="stop">Cancellation shared with the stage watchdog.</param>
    /// <returns>The asynchronous stage operation.</returns>
    internal async Task RunAsync(string model, BatchedNeuralEvalService first, CancellationTokenSource stop)
    {
        var nets = new List<BatchedNeuralEvalService> { first };
        using var monitorStop = new CancellationTokenSource();
        var watchdog = WatchAsync(stop, monitorStop.Token);
        try
        {
            int workers = Math.Min(Environment.ProcessorCount, plan.Limits.WorkersMax);
            while (nets.Count < workers)
            {
                var net = TorchSharpEvalServiceFactory.Create(GameModus.Backgammon, model, TorchSharp.torch.CPU, 128);
                nets.Add(net);
                await net.StartAsync(stop.Token);
            }

            int shardSize = smoke ? 10 : plan.Limits.ShardGames;
            while (smoke ? _games < 20 : _stats.Eligible < plan.Limits.PilotDecisions && complete?.Invoke() != true)
            {
                stop.Token.ThrowIfCancellationRequested();
                string path = Path.Combine(directory, $"games-{_games:D8}.jsonl.gz");
                if (!File.Exists(path + ".json"))
                {
                    CheckSpace();
                    await GenerateAsync(path, nets, shardSize, stop.Token);
                }

                var time = Stopwatch.StartNew();
                var shard = BatchFiles.Load<SearchShard>(path + ".json");
                if (shard.Schema != 1 || shard.FirstGame != _games || shard.Games != shardSize ||
                    BatchFiles.Digest(path) != shard.Digest)
                {
                    throw new InvalidDataException($"Invalid shard {path}");
                }

                await ReadAsync(path, shard, first, stop.Token);
                _validate += time.Elapsed.TotalSeconds;
                _games += shard.Games;
                _seconds += shard.Seconds;
                _export += shard.ExportSeconds;
                _bytes += new FileInfo(path).Length;
                var progress = new { games = _games, eligible = _stats.Eligible, bytes = _bytes, seconds = _seconds, utc = DateTimeOffset.UtcNow };
                BatchFiles.Save(Path.Combine(directory, "progress.json"), progress);
                Console.WriteLine(JsonSerializer.Serialize(progress));
            }

            if (consume != null)
            {
                return;
            }

            var timings = new
            {
                exportSeconds = _export, generationSeconds = _seconds - _export, workers,
                shardIndex = ShardIndex(directory, false), sampledGames = _sampleGames, sampleFullSeconds = _sampleFull,
                sampleSelectiveSeconds = _sampleSelective
            };
            var result = _stats.Report(smoke, _games, _extra, _bytes, _seconds, _validate, timings);
            BatchFiles.Save(Path.Combine(directory, smoke ? "smoke.json" : "pilot.json"), result);
        }
        finally
        {
            monitorStop.Cancel();
            await watchdog;
            foreach (var net in nets.Skip(1))
            {
                await net.StopAsync(CancellationToken.None);
                net.Dispose();
            }
        }
    }

    /// <summary>Binds the ordered shard markers to a completed report.</summary>
    /// <param name="directory">Stage directory.</param>
    /// <param name="verifyContent">Whether to verify each referenced payload.</param>
    /// <returns>Uppercase SHA-256 digest of the markers.</returns>
    internal static string ShardIndex(string directory, bool verifyContent)
    {
        using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        var markers = Directory.GetFiles(directory, "games-*.jsonl.gz.json").Order(StringComparer.Ordinal);
        foreach (var marker in markers)
        {
            var shard = BatchFiles.Load<SearchShard>(marker);
            if (verifyContent && shard.Digest != BatchFiles.Digest(marker[..^5]))
            {
                throw new InvalidDataException($"Corrupt shard: {marker}");
            }

            digest.AppendData(File.ReadAllBytes(marker));
        }

        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private async Task WatchAsync(CancellationTokenSource stop, CancellationToken end)
    {
        long previous = 0;
        var last = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(end))
            {
                var count = Interlocked.Read(ref _processed);
                Console.WriteLine($"{DateTimeOffset.UtcNow:O} {Path.GetFileName(directory)} turns processed {count}, verified games {_games}");
                if (count != previous)
                {
                    previous = count;
                    last.Restart();
                }

                if (last.Elapsed.TotalMinutes >= plan.Limits.StallMinutes)
                {
                    stop.Cancel();
                    return;
                }

                CheckSpace();
            }
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested)
        {
            // Normal stage shutdown.
        }
        catch
        {
            stop.Cancel();
            throw;
        }
    }

    private void CheckSpace()
    {
        var volume = DriveInfo.GetDrives().Where(d => directory.StartsWith(d.Name, StringComparison.Ordinal))
            .MaxBy(d => d.Name.Length);
        if (volume == null || volume.AvailableFreeSpace < (long)plan.Limits.FreeGiBReserve << 30)
        {
            throw new IOException("Free space reserve reached.");
        }
    }

    private async Task<List<SearchDecision>> GameAsync(int game, INeuralEvalService net, CancellationToken token, bool full = false)
    {
        var dice = new RolloutDice(_seed, _opening, game);
        var sampler = new Random(HashSeed(game));
        var rows = new List<SearchDecision>();
        var player = new SelfPlayEntry(net, BotLevel.Hard);
        bool forceAudit = smoke;
        var observer = new SearchDecisionObserver(game, net, plan.Search, _ =>
        {
            if (forceAudit || full)
            {
                forceAudit = false;
                return 0;
            }

            return sampler.NextSingle();
        }, row =>
        {
            rows.Add(row);
            Interlocked.Increment(ref _processed);
        });
        await SelfPlayRunner.PlayCaptureGameAsync(player, dice, dice.Roll(1, 2)[0] == 1,
            static (_, _, _) => { }, observer.ObserveAsync, token);
        return rows;
    }

    private int HashSeed(int game)
    {
        return unchecked((plan.Seeds.Sampling * 397 ^ _seed) + 104729 * game);
    }

    private async Task GenerateAsync(string path, List<BatchedNeuralEvalService> nets, int size, CancellationToken token)
    {
        int count = 0;
        long eligible = 0;
        var time = Stopwatch.StartNew();
        var export = new Stopwatch();
        using (var output = File.Create(path + ".tmp"))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        using (var writer = new StreamWriter(gzip))
        {
            for (int offset = 0; offset < size; offset += nets.Count)
            {
                var tasks = nets.Take(size - offset).Select((net, i) => GameAsync(_games + offset + i, net, token));
                var games = await Task.WhenAll(tasks);
                export.Start();
                foreach (var row in games.SelectMany(game => game))
                {
                    writer.WriteLine(JsonSerializer.Serialize(row, SearchBatchPlan.Json));
                    count++;
                    if (row.Legal >= 2)
                    {
                        eligible++;
                    }
                }

                export.Stop();
            }
        }

        token.ThrowIfCancellationRequested();
        File.Move(path + ".tmp", path, true);
        var shard = new SearchShard(1, _games, size, count, eligible, BatchFiles.Digest(path),
            time.Elapsed.TotalSeconds, export.Elapsed.TotalSeconds);
        BatchFiles.Save(path + ".json", shard);
    }

    private async Task ReadAsync(string path, SearchShard shard, INeuralEvalService net, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        int count = 0;
        long eligible = 0;
        int game = shard.FirstGame;
        int turn = 0;
        // Replay the first game alone, then time full Expert on the same Hard trajectory.
        var watch = Stopwatch.StartNew();
        var replay = await GameAsync(game, net, token);
        _sampleSelective += watch.Elapsed.TotalSeconds;
        watch.Restart();
        var full = await GameAsync(game, net, token, full: true);
        _sampleFull += watch.Elapsed.TotalSeconds;
        _sampleGames++;
        if (full.Count != replay.Count || full.Zip(replay).Any(r => r.First.Before != r.Second.Before ||
            r.First.Legal != r.Second.Legal || (r.Second.Candidates.Length > 0 &&
                r.Second.Candidates.Zip(r.First.Candidates).Any(c => c.First.Id != c.Second.Id ||
                    Math.Abs(c.First.Expert - c.Second.Expert) > 1e-5))))
        {
            throw new InvalidDataException("Full-search audit changed the trajectory or scores.");
        }

        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var d = JsonSerializer.Deserialize<SearchDecision>(line, SearchBatchPlan.Json)
                ?? throw new InvalidDataException("Null decision.");
            if (d.Game == game + 1)
            {
                if (game == shard.FirstGame && turn != replay.Count)
                {
                    throw new InvalidDataException("Incomplete first game.");
                }

                game++;
                turn = 0;
            }

            if (d.Game != game || d.Turn != ++turn || (d.Reason == "audit" && d.Candidates.Length != d.Legal) ||
                (d.Candidates.Length > 0 && SearchDecisionObserver.Best(d.Candidates, plan.Search.TieTolerance) != d.Winner))
            {
                throw new InvalidDataException($"Invalid decision {d.Game}/{d.Turn}");
            }

            foreach (var candidate in d.Candidates)
            {
                SearchDecisionObserver.Check(candidate);
            }

            if (game == shard.FirstGame)
            {
                CheckReplay(d, replay[turn - 1]);
                var boards = d.Candidates.Where(c => !c.Terminal).ToArray();
                foreach (var group in boards.Chunk(net.MaxBatchSize))
                {
                    var features = group.Select(c => c.Features).ToArray();
                    var raw = await net.PredictBatchAsync(features, token);
                    if (raw.Length != group.Length || raw.Zip(group).Any(pair =>
                        pair.First.Length != 5 || pair.First.Zip(pair.Second.Raw).Any(v =>
                            !float.IsFinite(v.First) || Math.Abs(v.First - v.Second) > 1e-5)))
                    {
                        throw new InvalidDataException("Stored features do not reproduce the Hard prediction.");
                    }
                }
            }

            count++;
            Interlocked.Increment(ref _processed);
            if (d.Legal >= 2)
            {
                eligible++;
            }

            if (smoke || _stats.Eligible < plan.Limits.PilotDecisions)
            {
                _stats.Add(d);
                if (d.Legal >= 2 && complete?.Invoke() != true)
                {
                    consume?.Invoke(d);
                }
            }
            else if (d.Legal >= 2)
            {
                _extra++;
            }
        }

        if (game + 1 != shard.FirstGame + shard.Games || count != shard.Rows || eligible != shard.Eligible)
        {
            throw new InvalidDataException("Shard counts differ.");
        }
    }

    /// <summary>Rejects a stored decision that differs from deterministic replay.</summary>
    /// <param name="d">Stored decision.</param>
    /// <param name="other">Replayed decision.</param>
    internal static void CheckReplay(SearchDecision d, SearchDecision other)
    {
        if (d.Game != other.Game || d.Turn != other.Turn || d.Phase != other.Phase || d.Duplicates != other.Duplicates ||
            Math.Abs(d.Gap - other.Gap) > 1e-5 || d.Before != other.Before || d.White != other.White || !d.Roll.SequenceEqual(other.Roll) ||
            d.Legal != other.Legal || d.Winner != other.Winner || d.Reason != other.Reason ||
            d.Candidates.Length != other.Candidates.Length)
        {
            throw new InvalidDataException("Replay decision differs.");
        }

        foreach (var (a, b) in d.Candidates.Zip(other.Candidates))
        {
            if (a.Id != b.Id || a.Terminal != b.Terminal || a.HardRank != b.HardRank ||
                a.Moves.Length != b.Moves.Length || a.Moves.Zip(b.Moves).Any(m => !m.First.SequenceEqual(m.Second)) ||
                Math.Abs(a.Hard - b.Hard) > 1e-5 || Math.Abs(a.Expert - b.Expert) > 1e-5 ||
                a.ExpertRank != b.ExpertRank || !a.Features.SequenceEqual(b.Features) ||
                a.Raw.Zip(b.Raw).Any(p => Math.Abs(p.First - p.Second) > 1e-5) ||
                a.Target.Zip(b.Target).Any(p => Math.Abs(p.First - p.Second) > 1e-5))
            {
                throw new InvalidDataException("Replay candidate differs.");
            }
        }
    }
}
