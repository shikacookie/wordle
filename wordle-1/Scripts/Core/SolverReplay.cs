using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WordleResearch.Core;

internal sealed record SolverReplay(string[] Guesses, int[] OmegaPath, int SolvedBoards)
{
    public static SolverReplay Run(WordRepository repository, int[] answerIndices, int guessLimit,
        GuessRecommendation[] opening, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var boards = answerIndices.Select(answer => new BoardLogic(repository, answer)).ToArray();
        var solver = new EntropySolver(repository);
        var tried = new HashSet<int>();
        var guesses = new List<string>(guessLimit);
        var omega = new List<int>(guessLimit + 1) { BoardLogic.TotalRemaining(boards) };
        int solved = 0;
        for (int step = 0; step < guessLimit && solved < boards.Length; step++)
        {
            token.ThrowIfCancellationRequested();
            var candidates = boards.Where(board => !board.IsSolved)
                .Select(board => board.SnapshotCandidates()).ToArray();
            var recommendations = step == 0 && opening?.Length > 0
                ? opening : solver.Analyze(candidates, token);
            int guess = PickGuess(repository, recommendations, candidates, tried);
            if (guess < 0)
                break;
            foreach (var board in boards)
            {
                token.ThrowIfCancellationRequested();
                if (board.IsSolved)
                    continue;
                board.ApplyGuess(guess);
                if (board.IsSolved)
                    solved++;
            }
            guesses.Add(repository.GetWord(guess));
            omega.Add(BoardLogic.TotalRemaining(boards));
        }
        return new SolverReplay(guesses.ToArray(), omega.ToArray(), solved);
    }

    private static int PickGuess(WordRepository repository, GuessRecommendation[] recommendations,
        int[][] candidates, HashSet<int> tried)
    {
        foreach (var recommendation in recommendations)
            if (repository.TryGetIndex(recommendation.Word, out int guess) && tried.Add(guess))
                return guess;

        // If all ranked probes were already tried, use a remaining answer candidate.
        foreach (var board in candidates.OrderBy(board => board.Length))
            foreach (int candidate in board)
                if (tried.Add(candidate))
                    return candidate;
        return -1;
    }
}
