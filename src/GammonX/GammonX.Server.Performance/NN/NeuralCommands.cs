using System.Globalization;
using System.Reflection;

using GammonX.Models.Enums;

namespace GammonX.Server.Performance.NN;

internal static class NeuralCommands
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            Console.WriteLine("""
                nn engine [--board 1|2|3] [--iterations N]
                nn profile|input-reuse [--board 1|2|3] [--backend torchsharp|onnx]
                nn eval [--board 1|2|3] [--level Hard|Expert] [--iterations N] [--backend torchsharp|onnx]
                nn inference|cpu-case|forward-sweep [--backend torchsharp|onnx]
                nn compare-backends
                nn cold-start-requests
                nn feature-parity --write PATH | --check PATH
                nn movegen-parity --write PATH | --check PATH
                nn cpu-tuning --baseline-threads N [--output-dir PATH] [--backend torchsharp|onnx]
                nn analysis [--games N] [--parallelism N] [--backend torchsharp|onnx]
                nn analysis-match [--match-length N] [--parallelism N] [--backend torchsharp|onnx]

                --backend defaults to GAMMONX_PERF_BACKEND, then torchsharp. Intra-op threads of both
                backends follow MKL_NUM_THREADS, then OMP_NUM_THREADS.
                """);
            return 0;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            if (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration != "Release")
            {
                throw new InvalidOperationException("Run neural benchmarks with -c Release.");
            }

            ApplyProcessorAffinity();

            var command = args[0];
            var options = ParseOptions(args[1..], command);
            var backend = NeuralBackend.Parse(options.GetValueOrDefault("--backend"));
            var iterations = Positive(options, "--iterations", NeuralBenchmarks.DefaultMeasurementIterations);
            var benchmark = new NeuralBenchmarks(Console.Out, backend, cancellation.Token, iterations);
            var board = Positive(options, "--board", 1);
            var roll1 = board == 2 ? 3 : 2;
            var level = options.GetValueOrDefault("--level", "Expert") switch
            {
                "Hard" => BotLevel.Hard,
                "Expert" => BotLevel.Expert,
                _ => throw new ArgumentException("--level must be Hard or Expert.")
            };
            await (command switch
            {
                "engine" or "eval" => benchmark.MeasureBoard(board, roll1, level, command == "engine"),
                "profile" => benchmark.ProfileTwoPlyPerformance(board, roll1, 2),
                "input-reuse" => benchmark.MeasureIdenticalInputs(board),
                "inference" => benchmark.MeasureSharedWorkerInference(),
                "cpu-case" => benchmark.MeasureCpuThreadAndBatchTuning(),
                "forward-sweep" => benchmark.MeasureForwardSweep(),
                "cold-start-requests" => benchmark.WriteColdStartRequests(),
                "feature-parity" => benchmark.CheckFeatureParity(
                    options.GetValueOrDefault("--write") ?? options.GetValueOrDefault("--check") ?? throw new ArgumentException("feature-parity needs --write PATH or --check PATH."),
                    options.ContainsKey("--write")),
                "movegen-parity" => benchmark.CheckMoveGenerationParity(
                    options.GetValueOrDefault("--write") ?? options.GetValueOrDefault("--check") ?? throw new ArgumentException("movegen-parity needs --write PATH or --check PATH."),
                    options.ContainsKey("--write")),
                "compare-backends" => benchmark.CompareBackends(),
                "cpu-tuning" => new CpuTuningStudy(CreateStudy(command, options, backend, cancellation.Token)).RunAsync(Positive(options, "--baseline-threads")),
                "analysis" => benchmark.MeasureGameAnalysis(Positive(options, "--games", 1), Positive(options, "--parallelism", 2)),
                "analysis-match" => benchmark.MeasureMatchAnalysis(Positive(options, "--match-length", 7), Positive(options, "--parallelism", 2)),
                _ => throw new ArgumentException($"Unknown neural benchmark: {command}")
            });
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    /// <summary>
    /// Pins the process to the processors of the hexadecimal mask in <c>GAMMONX_PERF_AFFINITY</c>.
    /// </summary>
    /// <remarks>
    /// Hybrid CPUs run the same work at different speeds on performance and efficiency cores;
    /// pinning keeps every sample on one core type.
    /// </remarks>
    private static void ApplyProcessorAffinity()
    {
        var mask = Environment.GetEnvironmentVariable("GAMMONX_PERF_AFFINITY");
        if (mask == null)
        {
            return;
        }

        var isMask = long.TryParse(mask, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) && value > 0;
        if (!isMask)
        {
            throw new ArgumentException("GAMMONX_PERF_AFFINITY must be a positive hexadecimal processor mask.");
        }

        // the platform check stays inline, so the platform compatibility analyzer recognizes the guard
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            process.ProcessorAffinity = new IntPtr(value);
            Console.WriteLine($"ProcessorAffinity=0x{value:X}");
            return;
        }

        throw new PlatformNotSupportedException("GAMMONX_PERF_AFFINITY is supported on Windows and Linux only.");
    }

    private static StudyProcesses CreateStudy(string command, Dictionary<string, string> options, NeuralBackend backend, CancellationToken token) =>
        new(options.GetValueOrDefault("--output-dir", Path.Combine("out", "performance", $"{command}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}")), backend, token);

    private static int Positive(Dictionary<string, string> options, string key, int? fallback = null)
    {
        if (!options.TryGetValue(key, out var value) && fallback.HasValue)
        {
            return fallback.Value;
        }
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
        {
            throw new ArgumentException($"{key} requires a positive integer.");
        }
        return number;
    }

    private static Dictionary<string, string> ParseOptions(string[] args, string command)
    {
        string[] supported = command switch
        {
            "engine" => ["--board", "--iterations"],
            "profile" or "input-reuse" => ["--board", "--backend"],
            "eval" => ["--board", "--level", "--iterations", "--backend"],
            "inference" or "cpu-case" or "forward-sweep" => ["--backend"],
            "feature-parity" or "movegen-parity" => ["--write", "--check"],
            "cpu-tuning" => ["--baseline-threads", "--output-dir", "--backend"],
            "analysis" => ["--games", "--parallelism", "--backend"],
            "analysis-match" => ["--match-length", "--parallelism", "--backend"],
            _ => []
        };
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];
            if (!supported.Contains(option) || options.ContainsKey(option))
            {
                throw new ArgumentException($"Unexpected or repeated option: {option}");
            }
            if (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for {option}.");
            }
            options.Add(option, args[i]);
        }
        return options;
    }
}
