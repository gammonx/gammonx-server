using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Tournament;
using GammonX.Mars.Training.Validation;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Train;

/// <summary>Trains one student, reloads its selected weights and runs a fixed evaluation.</summary>
internal static class SearchTrial
{
    /// <summary>Determines whether the selected model differs from its parent.</summary>
    /// <param name="epoch">Selected epoch.</param>
    /// <param name="student">Selected weights hash.</param>
    /// <param name="teacher">Parent weights hash.</param>
    /// <returns>True for a distinct trained checkpoint.</returns>
    internal static bool IsChallenger(int epoch, string student, string teacher)
    {
        return epoch > 0 && student != teacher;
    }

    /// <summary>Verifies the training inputs and executes a self-contained trial.</summary>
    /// <param name="request">Bound stage request.</param>
    /// <param name="plan">Training and evaluation settings.</param>
    /// <param name="parent">Parent weights.</param>
    /// <param name="teacher">Started evaluator for the parent.</param>
    /// <param name="token">Cancels the current operation.</param>
    /// <returns>Model identity, epoch diagnostics, benchmark and optional match.</returns>
    internal static async Task<object> RunAsync(SearchBatchRequest request, SearchBatchPlan plan, string parent,
        BatchedNeuralEvalService teacher, CancellationToken token)
    {
        var trial = request.Trial ?? throw new ArgumentException("Expected trial options.");
        var training = plan.Training ?? throw new InvalidDataException("Missing training settings.");
        var evaluation = plan.Evaluation ?? throw new InvalidDataException("Missing screen settings.");
        string source = Path.Combine(trial.ImportRun ?? request.Run, "prepare");
        var data = DatasetManifest.Open(source);
        if (data.Teacher != plan.Parent.Sha256 || data.Metadata != plan.Parent.MetadataSha256 ||
            data.Rows <= 0 || data.Rows % 40 != 0 || data.Validation != plan.Preparation?.Validation ||
            data.Benchmark != plan.Preparation.Benchmark || evaluation.ScreenHardGames < 100 ||
            trial.PauseAfter > training.EpochsMax)
        {
            throw new InvalidDataException("Invalid trial inputs or dataset shortfall.");
        }

        string folder = Path.Combine(request.Run, request.Stage);
        string output = Path.Combine(folder, $"training_net.{trial.Name}-run1.dat");
        string csv = Required($"{trial.Recipe}/training.csv");
        string validation = Required("training.val.csv");
        string benchmark = Required("benchmark.jsonl.gz");
        var settings = new NetTrainingMetadata(csv, validation, output, parent, training.EpochsMax, training.BatchSize,
            1, 2, training.LearningRate, training.EarlyStoppingPatience, training.MinimumDelta);
        var result = NetTrainer.Fit(settings, folder, plan.Seeds.Training, trial.PauseAfter, token);
        bool distinct = IsChallenger(result.Best, result.Weights, data.Teacher);
        object? match = null;
        var metrics = await Evaluate(output);
        if (distinct)
        {
            match = await Play(output);
        }
        else if (trial.Exercise && result.History.Count > 1)
        {
            string last = Path.Combine(folder, $"epoch-{result.History[^1].Epoch:D4}", "model.dat");
            if (BatchFiles.Digest(last) != data.Teacher)
            {
                match = await Play(last);
            }
        }

        return new
        {
            trial.Name, trial.Recipe, trial.Exercise, result, distinct, metrics, match,
            diagnosticOnly = trial.Exercise, parent = data.Teacher, validation = BatchFiles.Digest(validation),
            benchmark = BatchFiles.Digest(benchmark), selected = Path.GetFileName(output),
            metadata = BatchFiles.Digest(NetModelMetadata.GetPath(output))
        };

        string Required(string name)
        {
            if (!data.Files.ContainsKey(name))
            {
                throw new InvalidDataException($"Artifact not in manifest: {name}");
            }

            return DatasetManifest.Resolve(source, name);
        }

        async Task<object> Evaluate(string path)
        {
            using var student = TorchSharpEvalServiceFactory.Create(GameModus.Backgammon, path, TorchSharp.torch.CPU, 128);
            await student.StartAsync(token);
            try
            {
                return await SearchBenchmark.EvaluateAsync(benchmark, student, data.Benchmark, plan.Search.TieTolerance, token);
            }
            finally
            {
                await student.StopAsync(CancellationToken.None);
            }
        }

        async Task<object> Play(string path)
        {
            using var student = TorchSharpEvalServiceFactory.Create(GameModus.Backgammon, path, TorchSharp.torch.CPU, 128);
            await student.StartAsync(token);
            try
            {
                var a = new TournamentEntry(path, BotLevel.Hard, true, student);
                var b = new TournamentEntry(parent, BotLevel.Hard, false, teacher);
                int seed = plan.Seeds.Training;
                foreach (char c in trial.Name)
                {
                    seed = unchecked(31 * seed + c);
                }

                return await ScheduledMatch.RunAsync(Path.Combine(folder, "screen"), a, b, data.Teacher,
                    evaluation.ScreenHardGames, seed, token);
            }
            finally
            {
                await student.StopAsync(CancellationToken.None);
            }
        }
    }
}
