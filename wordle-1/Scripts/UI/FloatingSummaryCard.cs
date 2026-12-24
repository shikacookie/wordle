using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WordleResearch.Core;

namespace WordleResearch.UI;

internal partial class FloatingSummaryCard : Control
{
    private const int ContentPadding = 12;
    private static readonly Color WonColor = new("B7E4C7");
    private static readonly Color MissedColor = new("F8CFDA");
    private SolverReplay _cachedReplay;
    private Control _region;
    private Control _surface;
    private VBoxContainer _body;
    private VBoxContainer _review;
    private Label _solverGuesses;
    private Label _solverPath;
    private TactileButton _reviewButton;
    private Func<CancellationToken, Task<SolverReplay>> _replay;
    private CancellationTokenSource _request;
    private int _boardCount;
    private int _guessLimit;

    public void Present(Control region, BoardLogic[] boards, int limit, int[] playerOmega,
        Func<CancellationToken, Task<SolverReplay>> replay)
    {
        _region = region;
        _boardCount = boards.Length;
        _guessLimit = limit;
        _replay = replay;
        Name = "FloatingSummaryCard";
        ZIndex = 3;
        MouseFilter = MouseFilterEnum.Ignore;
        _region.ItemRectChanged += PlaceInSidebar;

        _surface = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_surface);
        _surface.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        CreamTheme.AddKeycapLayer(_surface, CreamTheme.Keycap(CreamTheme.Cocoa, 16), 4);
        var face = CreamTheme.AddKeycapLayer(_surface, CreamTheme.Keycap(CreamTheme.Background, 16), 0);
        var padding = new MarginContainer();
        face.AddChild(padding);
        padding.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            padding.AddThemeConstantOverride($"margin_{edge}", ContentPadding);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve };
        padding.AddChild(scroll);
        var body = _body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(body);
        body.MinimumSizeChanged += PlaceInSidebar;

        int solved = boards.Count(board => board.IsSolved);
        bool won = solved == boards.Length;
        int used = playerOmega.Length - 1;
        var status = new PanelContainer { CustomMinimumSize = new Vector2(0, 35) };
        status.AddThemeStyleboxOverride("panel", CreamTheme.Keycap(won ? WonColor : MissedColor, 16));
        body.AddChild(status);
        status.AddChild(Text(won ? $"SOLVED! ({used}/{limit})" : $"GAME OVER ({solved}/{boards.Length})", 18, true));
        if (!won)
            AddMissedAnswers(body, boards, boards.Length - solved);

        _reviewButton = new TactileButton { Text = "Ω REVIEW  +", CustomMinimumSize = new Vector2(0, 36),
            ToggleMode = true, FocusMode = FocusModeEnum.None };
        body.AddChild(_reviewButton);
        _review = new VBoxContainer { Visible = false };
        body.AddChild(_review);
        _review.AddChild(Text("TOTAL GUESSES", 16, true));
        var totals = new HBoxContainer();
        _review.AddChild(totals);
        var playerGuesses = Text($"YOU\n{used}/{limit}", 15, true);
        playerGuesses.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        totals.AddChild(playerGuesses);
        _solverGuesses = Text("2-STEP AI\n—", 15, true);
        _solverGuesses.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        totals.AddChild(_solverGuesses);
        _review.AddChild(Text("ΣΩ CONVERGENCE", 16, true));
        _review.AddChild(Text($"YOU\n{OmegaPath(playerOmega)}", 15));
        _solverPath = Text("2-STEP AI\n—", 15);
        _review.AddChild(_solverPath);
        _reviewButton.Toggled += expanded =>
        {
            _reviewButton.SetCaption(expanded ? "Ω REVIEW  −" : "Ω REVIEW  +");
            _review.Visible = expanded;
            if (expanded)
                RefreshReview();
            else
                scroll.ScrollVertical = 0;
        };
        PlaceInSidebar();

        _surface.Position = new Vector2(9, 0);
        _surface.Modulate = new Color(1, 1, 1, 0);
        var arrival = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        arrival.TweenProperty(_surface, "position:x", 0, 0.24);
        arrival.TweenProperty(_surface, "modulate:a", 1, 0.24);
    }

    private static void AddMissedAnswers(VBoxContainer body, BoardLogic[] boards, int missedCount)
    {
        body.AddChild(Text("ANSWERS", 15, true));
        var grid = new GridContainer { Columns = Math.Min(missedCount, boards.Length <= 4 ? 2 : 3) };
        grid.AddThemeConstantOverride("h_separation", 7);
        grid.AddThemeConstantOverride("v_separation", 7);
        body.AddChild(grid);
        for (int i = 0; i < boards.Length; i++)
        {
            if (boards[i].IsSolved)
                continue;

            var badge = new PanelContainer
            {
                MouseFilter = MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, boards.Length == 1 ? 60 : 42)
            };
            var style = CreamTheme.Box(MissedColor, CreamTheme.Cocoa, 2, 4, 0);
            style.SetCornerRadiusAll(16);
            badge.AddThemeStyleboxOverride("panel", style);
            var copy = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center,
                MouseFilter = MouseFilterEnum.Ignore };
            copy.AddThemeConstantOverride("separation", 0);
            copy.AddChild(Text($"{i + 1:00}", 13, true));
            copy.AddChild(Text(boards[i].Answer, boards.Length == 1 ? 28 : 13, true));
            badge.AddChild(copy);
            grid.AddChild(badge);
        }
    }

    public override void _ExitTree()
    {
        _request?.Cancel();
        if (IsInstanceValid(_region))
            _region.ItemRectChanged -= PlaceInSidebar;
    }

    private void PlaceInSidebar()
    {
        if (!IsInstanceValid(_region) || !IsInstanceValid(_body))
            return;
        var bounds = _region.GetGlobalRect();
        GlobalPosition = bounds.Position + new Vector2(8, 4);
        float availableHeight = Math.Max(0, bounds.Size.Y - 12);
        float contentHeight = _body.GetCombinedMinimumSize().Y + ContentPadding * 2;
        Size = new Vector2(Math.Max(0, bounds.Size.X - 24), Math.Min(contentHeight, availableHeight));
    }

    private async void RefreshReview()
    {
        if (_cachedReplay != null)
        {
            ShowReplay(_cachedReplay);
            return;
        }
        if (_request != null)
            return;

        _solverGuesses.Text = "2-STEP AI\n—";
        _solverPath.Text = "2-STEP AI\nREPLAYING…";
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var result = await _replay(request.Token);
            if (request.IsCancellationRequested || !IsInsideTree())
                return;
            _cachedReplay = result;
            ShowReplay(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!request.IsCancellationRequested && IsInsideTree())
            {
                _solverPath.Text = "AI REPLAY UNAVAILABLE";
                GD.PushError($"Could not replay solver: {exception}");
            }
        }
        finally
        {
            if (_request == request)
                _request = null;
        }
    }

    private void ShowReplay(SolverReplay replay)
    {
        string outcome = replay.SolvedBoards == _boardCount ? "" : $"\n{replay.SolvedBoards}/{_boardCount} solved";
        _solverGuesses.Text = $"2-STEP AI\n{replay.Guesses.Length}/{_guessLimit}{outcome}";
        string words = string.Join(" → ", replay.Guesses);
        _solverPath.Text = $"2-STEP AI\n{OmegaPath(replay.OmegaPath)}\nAI GUESSES\n{words}";
    }

    private static string OmegaPath(IEnumerable<int> counts) => string.Join(" → ",
        counts.Select(count => count.ToString("N0", CultureInfo.InvariantCulture)));

    private static Label Text(string text, int fontSize, bool center = false)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        return label;
    }
}
