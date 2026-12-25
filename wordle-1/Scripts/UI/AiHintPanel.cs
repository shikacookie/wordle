using System;
using System.Linq;
using Godot;
using WordleResearch.Core;

namespace WordleResearch.UI;

public partial class AiHintPanel : MarginContainer
{
    private const int RecommendationLimit = 3;
    private const int RecommendationHeight = 46;
    private Label _soloHeading;
    private Label _states;
    private Label _entropy;
    private readonly Label[] _frequentLetters = new Label[6];
    private Label _recommendationStatus;
    private VBoxContainer _recommendations;
    private Control _lettersTitle;
    private GridContainer _letterGrid;

    public event Action<string> RecommendationPressed;
    private bool HasSharedControls => _states != null && _entropy != null && _recommendations != null;
    internal bool CanShowSolo => HasSharedControls && _soloHeading != null;
    internal bool CanShowSolver => HasSharedControls && _recommendationStatus != null &&
        _letterGrid != null && _lettersTitle != null && _frequentLetters[^1] != null;

    public override void _Ready()
    {
        _soloHeading = GetNodeOrNull<Label>("%SoloTitle");
        var badges = GetNodeOrNull<HBoxContainer>("%StateBadges");
        _recommendations = GetNodeOrNull<VBoxContainer>("%Recommendations");
        _recommendationStatus = GetNodeOrNull<Label>("%RecommendationStatus");
        _letterGrid = GetNodeOrNull<GridContainer>("%FrequentLetters");
        _lettersTitle = GetNodeOrNull<Control>("%TopLettersTitle");
        if (badges == null || _recommendations == null)
        {
            GD.PushError("Hint panel is missing its badges or recommendation container.");
            return;
        }
        _states = AddBadge(badges, new Color("F8E8EE"), "Ω = —");
        _entropy = AddBadge(badges, new Color("F9E9BF"), "S = —");
        if (!GameConfig.EnableAiAssist)
            return;
        if (_letterGrid == null || _lettersTitle == null || _recommendationStatus == null)
        {
            GD.PushError("Hint panel is missing its solver controls.");
            return;
        }
        for (int i = 0; i < _frequentLetters.Length; i++)
        {
            var tag = new PanelContainer { ThemeTypeVariation = "LetterTag", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(74, 34), MouseFilter = MouseFilterEnum.Ignore };
            var label = new Label { Text = "—", ThemeTypeVariation = "LetterTagLabel", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            tag.AddChild(label);
            _letterGrid.AddChild(tag);
            _frequentLetters[i] = label;
        }
        SetRecommendationStatus("WAITING FOR BOARD…");
    }

    public void ShowSoloMode(int boardCount, int guessesLeft)
    {
        if (!CanShowSolo)
            return;
        _soloHeading.Show();
        _states.Text = $"BOARDS {boardCount:00}";
        UpdateSoloGuesses(guessesLeft);
        _recommendationStatus?.Hide();
        _lettersTitle?.Hide();
        _letterGrid?.Hide();
        ClearRecommendations();

        // Occupy the same footprint as the three recommendation keycaps.
        int height = RecommendationLimit * RecommendationHeight
            + (RecommendationLimit - 1) * _recommendations.GetThemeConstant("separation");
        var card = new PanelContainer { Name = "SoloChallengeCard", CustomMinimumSize = new Vector2(0, height),
            MouseFilter = MouseFilterEnum.Ignore };
        card.AddThemeStyleboxOverride("panel", CreamTheme.InfoSurface(new Color("FFF9F5"), radius: 12));
        _recommendations.AddChild(card);
        var copy = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        card.AddChild(copy);
        copy.AddThemeConstantOverride("separation", 4);

        var title = new Label { Text = "AI ASSIST OFF", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 21);
        copy.AddChild(title);
        copy.AddChild(new Label { Text = "HUMAN CHALLENGE", ThemeTypeVariation = "MutedLabel",
            HorizontalAlignment = HorizontalAlignment.Center });
    }

    public void UpdateSoloGuesses(int guessesLeft)
    {
        if (_entropy != null)
            _entropy.Text = $"LEFT {guessesLeft:00}";
    }

    public void ShowFocusedBoard(int index, bool solved, int candidateCount,
        double[] letterProbabilities)
    {
        string entropy = candidateCount == 0 ? "—" : FormattableString.Invariant($"{Math.Log2(candidateCount):F2}");
        _states.Text = FormattableString.Invariant($"Ω = {candidateCount:N0}");
        _entropy.Text = candidateCount == 0 ? "S = —" : $"S = {entropy} bits";
        _states.GetParent<Control>().TooltipText =
            $"BOARD {index + 1:00}" + (solved ? " (SOLVED)" : "");
        var top = Enumerable.Range(0, letterProbabilities.Length)
            .Where(i => letterProbabilities[i] > 0)
            .OrderByDescending(i => letterProbabilities[i]).ThenBy(i => i)
            .Take(_frequentLetters.Length).ToArray();
        for (int i = 0; i < _frequentLetters.Length; i++)
        {
            var label = _frequentLetters[i];
            bool hasLetter = i < top.Length;
            label.GetParent<Control>().Visible = hasLetter;
            if (!hasLetter)
                continue;

            int letter = top[i];
            double percent = letterProbabilities[letter] * 100;
            string formatted = percent < 1 ? "<1%" : FormattableString.Invariant($"{percent:F0}%");
            label.Text = $"{(char)('A' + letter)} {formatted}";
        }
    }

    public void SetRecommendationStatus(string status)
    {
        ClearRecommendations();
        _recommendationStatus.Text = status;
        _recommendationStatus.Show();
    }

    internal void HideRecommendations()
    {
        ClearRecommendations();
        _recommendationStatus.Hide();
    }

    public void ShowRecommendations(GuessRecommendation[] recommendations)
    {
        if (recommendations.Length == 0)
        {
            SetRecommendationStatus("NO SUGGESTIONS YET.");
            return;
        }
        ClearRecommendations();
        _recommendationStatus.Hide();
        foreach (var guess in recommendations.Take(RecommendationLimit))
        {
            string score = guess.ForcedBoardCount > 0 ? "ONLY ANSWER" : FormattableString.Invariant($"{guess.Bits:F2} bits");
            var card = new TactileButton { Text = $"{guess.Word}    {score}",
                FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, RecommendationHeight) };
            card.SetPalette(CreamTheme.Panel, CreamTheme.Panel.Darkened(0.06f));
            card.Pressed += () => RecommendationPressed?.Invoke(guess.Word);
            _recommendations.AddChild(card);
        }
    }

    private void ClearRecommendations()
    {
        foreach (var child in _recommendations.GetChildren())
        {
            _recommendations.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static Label AddBadge(HBoxContainer row, Color fill, string text)
    {
        var badge = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 44), MouseFilter = MouseFilterEnum.Pass };
        badge.AddThemeStyleboxOverride("panel", CreamTheme.InfoSurface(new Color(fill, 0.72f), radius: 12));
        row.AddChild(badge);
        var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        badge.AddChild(label);
        label.AddThemeFontSizeOverride("font_size", 17);
        return label;
    }
}
