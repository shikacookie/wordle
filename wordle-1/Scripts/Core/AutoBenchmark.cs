using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace WordleResearch.Core;

internal readonly record struct BenchmarkMode(int Boards, int Trials);
internal readonly record struct BenchmarkProgress(int Completed, int Total);

internal static class AutoBenchmark
{
    internal const int DefaultSeed = 20261224;
    internal static readonly IReadOnlyList<BenchmarkMode> DefaultModes = Array.AsReadOnly(new[]
    {
        new BenchmarkMode(1, 1000), new BenchmarkMode(4, 200),
        new BenchmarkMode(8, 200), new BenchmarkMode(16, 200)
    });

    private static readonly string[] StrategyIds = { "random", "one_step_greedy", "two_ply" };

    internal static BenchmarkReport Run(WordRepository repository, IReadOnlyList<BenchmarkMode> modes, int seed,
        IProgress<BenchmarkProgress> progress, CancellationToken token)
    {
        if (modes.Count == 0 || modes.Any(mode => mode.Trials <= 0 || mode.Boards <= 0 || mode.Boards > repository.Count))
            throw new ArgumentException("Benchmark sample or board count is out of range.", nameof(modes));

        var summary = new StringBuilder("boards,strategy,seed,lexicon_size,model_version,trials,guess_limit,successful_trials,mean_guesses,stddev_guesses,worst_guesses,solve_rate_pct,mean_decision_ms,mean_uncached_decision_ms,cached_openings,cold_opening_ms\n");
        var convergence = new StringBuilder("boards,strategy,seed,turn,trials,mean_sum_omega,mean_global_entropy_bits\n");
        int total = modes.Sum(mode => mode.Trials) * StrategyIds.Length;
        int completed = 0;
        progress?.Report(new BenchmarkProgress(0, total));
        var solver = new EntropySolver(repository);
        var tried = new bool[repository.Count];
        var union = new bool[repository.Count];
        var pool = Enumerable.Range(0, repository.Count).ToArray();

        foreach (var mode in modes)
        {
            int limit = mode.Boards + 5;
            var stats = StrategyIds.Select(_ => new StrategyStats(limit)).ToArray();
            var answers = new int[mode.Boards];
            var swaps = new int[mode.Boards];
            var sampling = new Random(MixSeed(seed, mode.Boards, -1));
            for (int trial = 0; trial < mode.Trials; trial++)
            {
                token.ThrowIfCancellationRequested();
                // Sample without replacement within each game. Undo the partial shuffle for reuse.
                for (int i = 0; i < answers.Length; i++)
                {
                    int j = swaps[i] = sampling.Next(i, pool.Length);
                    (pool[i], pool[j]) = (pool[j], pool[i]);
                    answers[i] = pool[i];
                }
                for (int i = answers.Length - 1; i >= 0; i--)
                    (pool[i], pool[swaps[i]]) = (pool[swaps[i]], pool[i]);

                for (int strategy = 0; strategy < StrategyIds.Length; strategy++)
                {
                    token.ThrowIfCancellationRequested();
                    RunTrial(repository, solver, answers, limit, strategy, stats[strategy], tried, union,
                        new Random(MixSeed(seed, mode.Boards, trial)), token);
                    progress?.Report(new BenchmarkProgress(++completed, total));
                }
            }

            for (int strategy = 0; strategy < StrategyIds.Length; strategy++)
            {
                var s = stats[strategy];
                string id = StrategyIds[strategy];
                double stddev = s.Trials > 1 ? Math.Sqrt(s.SquaredDeviation / (s.Trials - 1)) : 0;
                int uncached = s.Decisions - s.CachedOpenings;
                double solveRate = 100.0 * s.Successes / s.Trials;
                double meanMs = s.Decisions == 0 ? 0 : s.DecisionMilliseconds / s.Decisions;
                double uncachedMs = uncached == 0 ? 0 : s.UncachedMilliseconds / uncached;
                string coldMs = s.Opening.HasValue ? FormattableString.Invariant($"{s.ColdOpeningMilliseconds:F6}") : "";
                summary.AppendLine(FormattableString.Invariant($"{mode.Boards},{id},{seed},{repository.Count},{EntropySolver.OpeningModelVersion},{s.Trials},{limit},{s.Successes},{s.MeanGuesses:F6},{stddev:F6},{s.Worst},{solveRate:F6},{meanMs:F6},{uncachedMs:F6},{s.CachedOpenings},{coldMs}"));
                for (int turn = 0; turn <= limit; turn++)
                    convergence.AppendLine(FormattableString.Invariant($"{mode.Boards},{id},{seed},{turn},{s.Trials},{s.Omega[turn] / s.Trials:F6},{s.Entropy[turn] / s.Trials:F6}"));
            }
        }
        return new BenchmarkReport(summary.ToString(), convergence.ToString());
    }

    private static void RunTrial(WordRepository repository, EntropySolver solver, int[] answers, int limit,
        int strategy, StrategyStats stats, bool[] tried, bool[] union, Random random, CancellationToken token)
    {
        Array.Clear(tried);
        var boards = answers.Select(answer => new BoardLogic(repository, answer)).ToArray();
        int turn = 0;
        int omega = BoardLogic.TotalRemaining(boards);
        double entropy = GlobalEntropy(boards);
        stats.AddPoint(turn, omega, entropy);
        while (turn < limit && omega > 0)
        {
            token.ThrowIfCancellationRequested();
            bool cached = turn == 0 && stats.Opening.HasValue;
            var candidates = cached ? null : boards.Where(board => !board.IsSolved)
                .Select(board => board.SnapshotCandidates()).ToArray();
            long start = Stopwatch.GetTimestamp();
            int guess = cached ? stats.Opening.Value : strategy switch
            {
                0 => PickRandom(candidates, union, random),
                1 => solver.PickGreedyGuess(candidates, tried, token),
                _ => PickTwoPly(repository, solver, candidates, tried, token)
            };
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (guess < 0)
                break;
            if (turn == 0 && !cached && strategy != 0)
            {
                stats.Opening = guess;
                stats.ColdOpeningMilliseconds = elapsed;
            }
            stats.Decisions++;
            stats.DecisionMilliseconds += elapsed;
            if (cached)
                stats.CachedOpenings++;
            else
                stats.UncachedMilliseconds += elapsed;

            tried[guess] = true;
            foreach (var board in boards)
                board.ApplyGuess(guess);
            omega = BoardLogic.TotalRemaining(boards);
            entropy = GlobalEntropy(boards);
            stats.AddPoint(++turn, omega, entropy);
        }

        // Keep the same sample count at every turn, including solved or exhausted trials.
        for (int t = turn + 1; t <= limit; t++)
            stats.AddPoint(t, omega, entropy);
        stats.FinishTrial(turn, omega == 0);
    }

    private static int PickRandom(int[][] boards, bool[] union, Random random)
    {
        // Reservoir sampling chooses each distinct remaining candidate with equal probability.
        Array.Clear(union);
        int selected = -1, seen = 0;
        foreach (var board in boards)
            foreach (int candidate in board)
            {
                if (union[candidate])
                    continue;
                union[candidate] = true;
                if (random.Next(++seen) == 0)
                    selected = candidate;
            }
        return selected;
    }

    private static int PickTwoPly(WordRepository repository, EntropySolver solver, int[][] candidates,
        bool[] tried, CancellationToken token)
    {
        foreach (var recommendation in solver.Analyze(candidates, token))
            if (repository.TryGetIndex(recommendation.Word, out int index) && !tried[index])
                return index;
        foreach (var board in candidates.OrderBy(board => board.Length))
            foreach (int candidate in board)
                if (!tried[candidate])
                    return candidate;
        return -1;
    }

    private static double GlobalEntropy(BoardLogic[] boards)
    {
        double sum = 0;
        foreach (var board in boards)
            if (!board.IsSolved && board.CandidateCount > 0)
                sum += Math.Log2(board.CandidateCount);
        return sum;
    }

    private static int MixSeed(int seed, int boards, int trial) =>
        unchecked((seed * 397 ^ boards) * 397 ^ trial);

    private sealed class StrategyStats
    {
        public readonly double[] Omega;
        public readonly double[] Entropy;
        public int Trials, Successes, Worst, Decisions, CachedOpenings;
        public int? Opening;
        public double MeanGuesses, SquaredDeviation, DecisionMilliseconds, UncachedMilliseconds, ColdOpeningMilliseconds;

        public StrategyStats(int limit)
        {
            Omega = new double[limit + 1];
            Entropy = new double[limit + 1];
        }

        public void AddPoint(int turn, int omega, double entropy)
        {
            Omega[turn] += omega;
            Entropy[turn] += entropy;
        }

        public void FinishTrial(int guesses, bool succeeded)
        {
            Trials++;
            if (succeeded)
                Successes++;
            Worst = Math.Max(Worst, guesses);
            double delta = guesses - MeanGuesses;
            MeanGuesses += delta / Trials;
            SquaredDeviation += delta * (guesses - MeanGuesses);
        }
    }
}

internal sealed record BenchmarkReport(string SummaryCsv, string ConvergenceCsv)
{
    internal void WriteCsv(string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
        string staging = Path.Combine(directory, $".benchmark_{Guid.NewGuid():N}");
        string summaryTemp = staging + "_summary.tmp";
        string convergenceTemp = staging + "_convergence.tmp";
        try
        {
            File.WriteAllText(summaryTemp, SummaryCsv, Encoding.UTF8);
            File.WriteAllText(convergenceTemp, ConvergenceCsv, Encoding.UTF8);
            for (int sequence = 1; ; sequence++)
            {
                token.ThrowIfCancellationRequested();
                string run = sequence == 1 ? timestamp : $"{timestamp}_{sequence}";
                string summary = Path.Combine(directory, $"benchmark_summary_{run}.csv");
                string convergence = Path.Combine(directory, $"benchmark_convergence_{run}.csv");
                if (File.Exists(summary) || File.Exists(convergence))
                    continue;

                // The non-overwriting move reserves this name even if another process is exporting.
                try
                {
                    File.Move(summaryTemp, summary);
                }
                catch (IOException) when (File.Exists(summary))
                {
                    continue;
                }

                try
                {
                    File.Move(convergenceTemp, convergence);
                }
                catch
                {
                    File.Delete(summary);
                    throw;
                }
                return;
            }
        }
        finally
        {
            File.Delete(summaryTemp);
            File.Delete(convergenceTemp);
        }
    }
}
