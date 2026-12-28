using System.IO.Compression;
using System.Text.Json;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;

namespace GammonX.Mars.Training.Validation;

/// <summary>Scores a student against all legal alternatives without changing the frozen teacher.</summary>
internal static class SearchBenchmark
{
    /// <summary>Computes the regret of the highest scoring student move, preferring the first exact tie.</summary>
    /// <param name="candidates">Teacher candidates in original order.</param>
    /// <param name="scores">Student equity for each candidate.</param>
    /// <param name="tolerance">Teacher tie tolerance.</param>
    /// <returns>Zero for tied best, otherwise lost equity.</returns>
    internal static double Regret(SearchCandidate[] candidates, double[] scores, double tolerance)
    {
        if (scores.Length != candidates.Length || scores.Length < 2 || scores.Any(s => !double.IsFinite(s)))
        {
            throw new InvalidDataException("Invalid benchmark scores.");
        }

        int index = Array.IndexOf(scores, scores.Max());
        double loss = candidates.Max(c => c.Expert) - candidates[index].Expert;
        return loss <= tolerance ? 0 : loss;
    }

    /// <summary>Evaluates the held-out gzip stream with a reloaded network.</summary>
    /// <param name="path">Frozen full-search decisions.</param>
    /// <param name="student">Started evaluator.</param>
    /// <param name="expected">Expected decision count.</param>
    /// <param name="tolerance">Teacher tie tolerance.</param>
    /// <param name="token">Cancels evaluation.</param>
    /// <returns>Agreement and regret statistics by phase and original disagreement.</returns>
    internal static async Task<object> EvaluateAsync(string path, INeuralEvalService student, int expected,
        double tolerance, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var groups = new Dictionary<string, List<double>>();
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var row = JsonSerializer.Deserialize<SearchDecision>(line, SearchBatchPlan.Json)
                ?? throw new InvalidDataException("Missing benchmark decision.");
            var candidates = row.Candidates;
            if (row.Reason != "audit" || candidates.Length != row.Legal ||
                SearchDecisionObserver.Best(candidates, tolerance) != row.Winner)
            {
                throw new InvalidDataException("Expected a complete full-search decision.");
            }

            var scores = new double[row.Legal];
            int index = 0;
            foreach (var chunk in candidates.Chunk(student.MaxBatchSize))
            {
                var features = chunk.Select(c => c.Features).ToArray();
                var predictions = await student.PredictBatchAsync(features, token);
                if (predictions.Length != chunk.Length)
                {
                    throw new InvalidDataException("Incomplete benchmark predictions.");
                }

                for (int i = 0; i < chunk.Length; i++)
                {
                    if (predictions[i].Length != 5 || !GameOutcomeConstraintValidator.Validate(predictions[i]).IsValid)
                    {
                        throw new InvalidDataException("Invalid student probabilities.");
                    }

                    scores[index++] = chunk[i].Terminal ? chunk[i].Hard : RolloutPositionResult.Equity(predictions[i]);
                }
            }

            var loss = Regret(candidates, scores, tolerance);
            string type = row.Winner == 0 ? "agreement" : "disagreement";
            foreach (var key in new[] { "all", row.Phase, type, $"{row.Phase}.{type}" })
            {
                if (!groups.TryGetValue(key, out var losses))
                {
                    losses = [];
                    groups.Add(key, losses);
                }

                losses.Add(loss);
            }

            if (++count % 5000 == 0)
            {
                Console.WriteLine($"Benchmark {count}/{expected}");
            }
        }

        if (count != expected || expected <= 0)
        {
            throw new InvalidDataException("Benchmark count mismatch.");
        }

        return groups.ToDictionary(g => g.Key, g => new
        {
            count = g.Value.Count, meanRegret = g.Value.Average(),
            agreement = g.Value.Average(v => v == 0 ? 1d : 0),
            above020 = g.Value.Average(v => v > 0.02 ? 1d : 0),
            above050 = g.Value.Average(v => v > 0.05 ? 1d : 0),
            above100 = g.Value.Average(v => v > 0.1 ? 1d : 0)
        });
    }
}
