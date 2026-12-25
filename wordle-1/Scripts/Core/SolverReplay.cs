using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WordleResearch.Core;

internal sealed record TurningPoint(int Turn, string PlayerGuess, string AiGuess,
    int WordsBefore, int WordsAfter, double AiExpectedWords);

internal sealed record SolverReplay(double PlayerBitsPerGuess, double AiBitsPerGuess,
    TurningPoint KeyTurn, bool MatchedAiPace)
{
    public static SolverReplay Run(WordRepository repository, int[] answerIndices, int guessLimit,
        int[] playerGuesses, GuessRecommendation[] opening, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var solver = new EntropySolver(repository);
        var aiBoards = CreateBoards(repository, answerIndices);
        var aiGuesses = new List<int>(guessLimit);
        var tried = new HashSet<int>();
        double initialEntropy = BoardLogic.TotalUncertainty(aiBoards);
        while (aiGuesses.Count < guessLimit && BoardLogic.TotalRemaining(aiBoards) > 0)
        {
            token.ThrowIfCancellationRequested();
            int guess = Recommend(repository, solver, SnapshotUnsolved(aiBoards), tried,
                aiGuesses.Count == 0 ? opening : null, token);
            if (guess < 0)
                break;
            tried.Add(guess);
            ApplySharedGuess(aiBoards, guess, token);
            aiGuesses.Add(guess);
        }

        var playerBoards = CreateBoards(repository, answerIndices);
        tried.Clear();
        bool matched = true;
        bool narrowedEveryTurn = true;
        double largestGap = 0;
        TurningPoint keyTurn = null;
        for (int turn = 0; turn < playerGuesses.Length; turn++)
        {
            token.ThrowIfCancellationRequested();
            int actual = playerGuesses[turn];
            // While the paths agree they share the same board state and previously tried words.
            bool samePrefix = matched && turn < aiGuesses.Count;
            var candidates = turn > 0 || !samePrefix ? SnapshotUnsolved(playerBoards) : null;
            int recommended = samePrefix ? aiGuesses[turn]
                : Recommend(repository, solver, candidates, tried, turn == 0 ? opening : null, token);
            matched &= recommended == actual;
            int before = BoardLogic.TotalRemaining(playerBoards);
            double expected = turn > 0 && recommended >= 0
                ? ExpectedWordsLeft(repository, recommended, candidates, token) : before;
            ApplySharedGuess(playerBoards, actual, token);
            tried.Add(actual);
            int after = BoardLogic.TotalRemaining(playerBoards);
            narrowedEveryTurn &= after < before;
            double gap = after - expected;
            if (turn > 0 && recommended >= 0 && gap > largestGap + 1e-9)
            {
                largestGap = gap;
                keyTurn = new TurningPoint(turn + 1, repository.GetWord(actual), repository.GetWord(recommended),
                    before, after, expected);
            }
        }

        double playerAverage = AverageGain(initialEntropy, playerBoards, playerGuesses.Length);
        double aiAverage = AverageGain(initialEntropy, aiBoards, aiGuesses.Count);
        bool matchedAiPace = narrowedEveryTurn && playerGuesses.Length <= aiGuesses.Count
            && BoardLogic.TotalRemaining(playerBoards) == 0;
        return new SolverReplay(playerAverage, aiAverage, keyTurn, matchedAiPace);
    }

    private static double ExpectedWordsLeft(WordRepository repository, int guessIndex,
        int[][] boards, CancellationToken token)
    {
        var entries = repository.Entries;
        var guess = entries[guessIndex];
        Span<int> counts = stackalloc int[WordRepository.PatternCount];
        double expected = 0;
        foreach (var candidates in boards)
        {
            token.ThrowIfCancellationRequested();
            if (candidates.Length == 0)
                continue;
            counts.Clear();
            foreach (int candidate in candidates)
                counts[WordRepository.EncodePattern(guess, entries[candidate])]++;
            for (int pattern = 0; pattern < counts.Length; pattern++)
            {
                // A solved board contributes no remaining candidates to the total.
                if (pattern == WordRepository.SolvedPattern)
                    continue;
                int count = counts[pattern];
                expected += (double)count / candidates.Length * count;
            }
        }
        return expected;
    }

    private static BoardLogic[] CreateBoards(WordRepository repository, int[] answers) =>
        answers.Select(answer => new BoardLogic(repository, answer)).ToArray();

    private static double AverageGain(double initial, BoardLogic[] boards, int guesses) =>
        guesses == 0 ? 0 : (initial - BoardLogic.TotalUncertainty(boards)) / guesses;

    private static void ApplySharedGuess(BoardLogic[] boards, int guess, CancellationToken token)
    {
        foreach (var board in boards)
        {
            token.ThrowIfCancellationRequested();
            board.ApplyGuess(guess);
        }
    }

    private static int[][] SnapshotUnsolved(BoardLogic[] boards) =>
        boards.Where(board => !board.IsSolved).Select(board => board.SnapshotCandidates()).ToArray();

    private static int Recommend(WordRepository repository, EntropySolver solver, int[][] candidates,
        HashSet<int> tried, GuessRecommendation[] opening, CancellationToken token)
    {
        var recommendations = opening?.Length > 0 ? opening : solver.Analyze(candidates, token);
        foreach (var recommendation in recommendations)
            if (repository.TryGetIndex(recommendation.Word, out int guess) && !tried.Contains(guess))
                return guess;

        foreach (var board in candidates.OrderBy(board => board.Length))
            foreach (int candidate in board)
                if (!tried.Contains(candidate))
                    return candidate;
        return -1;
    }
}
