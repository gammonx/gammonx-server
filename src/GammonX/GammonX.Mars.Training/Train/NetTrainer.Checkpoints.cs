using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.TorchSharp.Nets;
using GammonX.Mars.Training.Data;
using GammonX.Models.Enums;

using static TorchSharp.torch;
using static TorchSharp.torch.nn;

namespace GammonX.Mars.Training.Train;

/// <summary>Captures a completed epoch and the files needed to continue from that boundary.</summary>
/// <param name="Epoch">Zero for the original model.</param>
/// <param name="Updates">Accumulated successful optimizer steps.</param>
/// <param name="Training">Training diagnostics after epoch zero.</param>
/// <param name="Validation">Shared validation diagnostics.</param>
/// <param name="LearningRate">Learning rate after scheduler update.</param>
/// <param name="Files">Checkpoint payload digests.</param>
internal sealed record TrainingEpoch(int Epoch, long Updates, EpochMetricsResult? Training, EpochMetricsResult Validation,
    double LearningRate, Dictionary<string, string> Files);

/// <summary>Describes a selected model and the complete epoch sequence.</summary>
/// <param name="Best">Selected validation epoch, including zero.</param>
/// <param name="History">Training and validation history.</param>
/// <param name="Weights">Digest of the selected weights.</param>
internal sealed record TrainingOutcome(int Best, List<TrainingEpoch> History, string Weights);

public static partial class NetTrainer
{
    /// <summary>Generates a reproducible permutation without separating adjacent pair rows.</summary>
    /// <param name="count">Even row count.</param>
    /// <param name="seed">Order seed.</param>
    /// <param name="epoch">One-based training epoch.</param>
    /// <returns>Flattened row order.</returns>
    internal static int[] PairOrder(int count, int seed, int epoch)
    {
        if (count <= 0 || count % 2 != 0)
        {
            throw new InvalidDataException("An even positive training size is required.");
        }

        var units = Enumerable.Range(0, count / 2).ToArray();
        var rng = new Random(unchecked(seed + epoch * 104729));
        rng.Shuffle(units);
        var order = new int[count];
        for (int i = 0; i < units.Length; i++)
        {
            order[2 * i] = 2 * units[i];
            order[2 * i + 1] = 2 * units[i] + 1;
        }

        return order;
    }

    /// <summary>Resumes CPU training at a verified epoch with isolated caches and one ordered producer.</summary>
    /// <param name="settings">Existing Mars training settings.</param>
    /// <param name="directory">Private directory for this trial.</param>
    /// <param name="seed">Torch and row order seed.</param>
    /// <param name="pauseAfter">Optional epoch at which to stop once after sealing a checkpoint.</param>
    /// <param name="token">Cancels at batch or epoch boundaries.</param>
    /// <returns>The selected weights and training history.</returns>
    internal static TrainingOutcome Fit(NetTrainingMetadata settings, string directory, int seed, int? pauseAfter,
        CancellationToken token)
    {
        settings.Validate();
        if (settings.BatchSize % 2 != 0 || settings.ShuffleLabels || settings.InputModelPath == null)
        {
            throw new InvalidDataException("Expected even batches and a frozen input checkpoint.");
        }

        var cache = Directory.CreateDirectory(Path.Combine(directory, "cache")).FullName;
        string trainBin = Path.Combine(cache, "train.bin");
        string valBin = Path.Combine(cache, "validation.bin");
        var train = BinaryBatchEnumerator.ScanCsvAndConvertToBinary(settings.TrainCsvPath, trainBin, 5);
        var val = BinaryBatchEnumerator.ScanCsvAndConvertToBinary(settings.ValCsvPath, valBin, 5);
        if (train.featureCount != 216 || val.featureCount != 216 || val.rowCount <= 0)
        {
            throw new InvalidDataException("Incorrect training dimensions.");
        }

        var history = new List<TrainingEpoch>();
        for (int epoch = 0; epoch <= settings.Epochs; epoch++)
        {
            var path = EpochPath(epoch);
            string marker = Path.Combine(path, "sealed.json");
            if (!File.Exists(marker))
            {
                if (Directory.EnumerateFiles(directory, "sealed.json", SearchOption.AllDirectories).Count() != epoch)
                {
                    throw new InvalidDataException("Missing intermediate training epoch.");
                }

                break;
            }

            var result = BatchFiles.Load<TrainingEpoch>(marker);
            if (result.Epoch != epoch || result.Files.Count != 4 ||
                result.Files.Any(file => BatchFiles.Digest(DatasetManifest.Resolve(path, file.Key)) != file.Value))
            {
                throw new InvalidDataException("Damaged training checkpoint.");
            }

            history.Add(result);
        }

        manual_seed(seed);
        var start = history.Count == 0 ? settings.InputModelPath : Path.Combine(EpochPath(history.Count - 1), "model.dat");
        using var model = NetModelFactory.CreateForModel(GameModus.Backgammon, start, CPU);
        model.ConfigureTraining(settings);
        using var optimizer = optim.AdamW(model.GetParameters(), lr: settings.LearningRate, weight_decay: 1e-4);
        var scheduler = optim.lr_scheduler.ReduceLROnPlateau(optimizer, factor: 0.66, patience: 3,
            threshold: settings.MinimumDelta, threshold_mode: "abs");
        using var loss = BCELoss();
        using var diagnostic = BCELoss(reduction: Reduction.None);
        int best = 0;
        long updates = 0;
        // ReduceLROnPlateau is deterministic given the ordered validation history.
        foreach (var item in history)
        {
            Observe(item.Epoch, item.Validation.Loss);
            updates = item.Updates;
        }

        if (history.Count > 0)
        {
            var checkpoint = EpochPath(history.Count - 1);
            optimizer.load_state_dict(Path.Combine(checkpoint, "adam.bin"));
            using var rng = load(Path.Combine(checkpoint, "rng.bin"));
            set_rng_state(rng);
            if (optimizer.ParamGroups.First().LearningRate != history[^1].LearningRate)
            {
                throw new InvalidDataException("Scheduler learning rate mismatch on resume.");
            }
        }

        int[] valOrder = Enumerable.Range(0, val.rowCount).ToArray();
        for (int epoch = history.Count; epoch <= settings.Epochs; epoch++)
        {
            token.ThrowIfCancellationRequested();
            if (epoch - 1 - best >= settings.EarlyStoppingPatience)
            {
                break;
            }

            EpochMetricsResult? metrics = null;
            if (epoch > 0)
            {
                var trainOrder = PairOrder(train.rowCount, seed, epoch);
                var batches = Batches(trainBin, trainOrder);
                model.Train();
                metrics = RunEpochStreaming(model, optimizer, loss, diagnostic, batches, 5, true, () =>
                {
                    updates++;
                    token.ThrowIfCancellationRequested();
                });
                Check(metrics, train.rowCount);
            }

            model.Eval();
            EpochMetricsResult validation;
            using (no_grad())
            {
                var batches = Batches(valBin, valOrder);
                validation = RunEpochStreaming(model, optimizer, loss, diagnostic, batches, 5, false);
            }

            Check(validation, val.rowCount);
            Observe(epoch, validation.Loss);
            var folder = Directory.CreateDirectory(EpochPath(epoch)).FullName;
            model.Save(Path.Combine(folder, "model.dat"));
            optimizer.save_state_dict(Path.Combine(folder, "adam.bin"));
            using (var rng = get_rng_state())
            {
                save(rng, Path.Combine(folder, "rng.bin"));
            }

            string[] payload = ["model.dat", "model.dat.meta.json", "adam.bin", "rng.bin"];
            var files = payload.ToDictionary(x => x, x => BatchFiles.Digest(Path.Combine(folder, x)));
            var result = new TrainingEpoch(epoch, updates, metrics, validation, optimizer.ParamGroups.First().LearningRate, files);
            BatchFiles.Save(Path.Combine(folder, "sealed.json"), result);
            history.Add(result);
            Console.WriteLine($"Epoch {epoch}, updates {updates}, validation {validation.Loss:G9}, best {best}");
            if (pauseAfter == epoch)
            {
                throw new OperationCanceledException("Controlled stop after completed checkpoint.");
            }
        }

        model.Load(Path.Combine(EpochPath(best), "model.dat"));
        model.ConfigureTraining(settings);
        model.Save(settings.OutputModelPath);
        return new TrainingOutcome(best, history, BatchFiles.Digest(settings.OutputModelPath));

        string EpochPath(int epoch)
        {
            return Path.Combine(directory, $"epoch-{epoch:D4}");
        }

        void Observe(int epoch, float value)
        {
            if (epoch > 0 && value < history[best].Validation.Loss - settings.MinimumDelta)
            {
                best = epoch;
            }

            scheduler.step(value);
        }

        BinaryBatchEnumerator Batches(string file, int[] order)
        {
            return new BinaryBatchEnumerator(file, settings.BatchSize, 5, 216, order, CPU, null, 1, 2);
        }

        static void Check(EpochMetricsResult metrics, long expected)
        {
            if (metrics.RowCount != expected || !float.IsFinite(metrics.Loss) ||
                metrics.PerOutputLosses.Any(v => !float.IsFinite(v)))
            {
                throw new InvalidDataException("Incomplete epoch or invalid BCE.");
            }
        }
    }
}
