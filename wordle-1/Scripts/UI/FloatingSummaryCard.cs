using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WordleResearch.Core;

namespace WordleResearch.UI;

internal partial class FloatingSummaryCard : Control
{
    private const int ContentPadding = 12;
    private const int ReviewPadding = 8;
    private static readonly Color WonColor = new("B7E4C7");
    private static readonly Color MissedColor = new("F8CFDA");
    private SolverReplay _cachedReplay;
    private Control _region;
    private Control _sidebar;
    private Viewport _viewport;
    private bool _alignmentQueued;
    private Control _surface;
    private VBoxContainer _body;
    private VBoxContainer _review;
    private Label _playerEfficiency;
    private Label _solverEfficiency;
    private Label _turnSummary;
    private TactileButton _reviewButton;
    private Func<CancellationToken, Task<SolverReplay>> _replay;
    private CancellationTokenSource _request;
    private bool _luckyFirstGuess;

    public void Present(Control region, BoardLogic[] boards, int used, int limit,
        Func<CancellationToken, Task<SolverReplay>> replay)
    {
        _region = region;
        _replay = replay;
        Name = "FloatingSummaryCard";
        ZIndex = 3;
        MouseFilter = MouseFilterEnum.Ignore;
        _region.ItemRectChanged += PlaceInSidebar;
        // Centering can move the sidebar without changing the hint panel's local rectangle.
        _sidebar = region.GetParent<Control>().GetParent<Control>();
        _sidebar.ItemRectChanged += QueueSidebarAlignment;
        _viewport = GetViewport();
        _viewport.SizeChanged += QueueSidebarAlignment;

        _surface = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_surface);
        _surface.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var cardStyle = CreamTheme.Box(CreamTheme.Background, CreamTheme.Border, 1, 0, 0);
        cardStyle.SetCornerRadiusAll(16);
        var face = CreamTheme.AddKeycapLayer(_surface, cardStyle, 0);
        var padding = new MarginContainer();
        face.AddChild(padding);
        padding.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            padding.AddThemeConstantOverride($"margin_{edge}", ContentPadding);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever };
        padding.AddChild(scroll);
        var body = _body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(body);
        body.MinimumSizeChanged += PlaceInSidebar;

        int solved = boards.Count(board => board.IsSolved);
        bool won = solved == boards.Length;
        _luckyFirstGuess = won && used == 1;
        var status = new PanelContainer { CustomMinimumSize = new Vector2(0, 35), MouseFilter = MouseFilterEnum.Ignore };
        status.AddThemeStyleboxOverride("panel", CreamTheme.InfoSurface(new Color(won ? WonColor : MissedColor, 0.78f), radius: 12));
        body.AddChild(status);
        status.AddChild(Text(won ? $"SOLVED! ({used}/{limit})" : $"GAME OVER ({solved}/{boards.Length})", 18, true));
        if (!won)
            AddMissedAnswers(body, boards, boards.Length - solved);

        _reviewButton = new TactileButton { Text = "Ω REVIEW  +", CustomMinimumSize = new Vector2(0, 36),
            ToggleMode = true, FocusMode = FocusModeEnum.None };
        body.AddChild(_reviewButton);
        _review = new VBoxContainer { Visible = false };
        body.AddChild(_review);
        var totalsSection = AddReviewSection(_review, new Color(CreamTheme.Panel, 0.65f));
        totalsSection.AddChild(Text("AVG BITS / GUESS", 16, true));
        var totals = new HBoxContainer();
        totalsSection.AddChild(totals);
        _playerEfficiency = Text("YOU\n—", 15, true);
        _playerEfficiency.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        totals.AddChild(_playerEfficiency);
        _solverEfficiency = Text("2-STEP AI\n—", 15, true);
        _solverEfficiency.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        totals.AddChild(_solverEfficiency);
        var turningPoint = AddReviewSection(_review, new Color("F8EDDFB3"));
        turningPoint.AddChild(Text("WEAKEST GUESS", 16, true));
        _turnSummary = Text(_luckyFirstGuess ? "Lucky 1st Guess!" : "—", 14);
        turningPoint.AddChild(_turnSummary);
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
            badge.AddThemeStyleboxOverride("panel", CreamTheme.InfoSurface(new Color(MissedColor, 0.72f), 4, 0, 12));
            var copy = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center,
                MouseFilter = MouseFilterEnum.Ignore };
            copy.AddThemeConstantOverride("separation", 0);
            copy.AddChild(Text($"{i + 1:00}", 13, true));
            copy.AddChild(Text(boards[i].Answer, boards.Length == 1 ? 28 : 13, true));
            badge.AddChild(copy);
            grid.AddChild(badge);
        }
    }

    private static VBoxContainer AddReviewSection(VBoxContainer review, Color fill)
    {
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", CreamTheme.InfoSurface(fill, ReviewPadding, 6, 10));
        var content = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        panel.AddChild(content);
        review.AddChild(panel);
        return content;
    }

    public override void _ExitTree()
    {
        _request?.Cancel();
        if (IsInstanceValid(_region))
            _region.ItemRectChanged -= PlaceInSidebar;
        if (IsInstanceValid(_sidebar))
            _sidebar.ItemRectChanged -= QueueSidebarAlignment;
        if (IsInstanceValid(_viewport))
            _viewport.SizeChanged -= QueueSidebarAlignment;
    }

    private void QueueSidebarAlignment()
    {
        if (_alignmentQueued)
            return;
        _alignmentQueued = true;
        // Let Godot recalculate the centered layout before reading global positions.
        Callable.From(() =>
        {
            _alignmentQueued = false;
            if (IsInstanceValid(this) && IsInsideTree())
                PlaceInSidebar();
        }).CallDeferred();
    }

    private void PlaceInSidebar()
    {
        if (!IsInstanceValid(_region) || !IsInstanceValid(_body))
            return;
        var bounds = _region.GetGlobalRect();
        GlobalPosition = bounds.Position + new Vector2(8, 4);
        float cardWidth = Math.Max(0, bounds.Size.X - 24);
        if (_turnSummary != null)
        {
            float lineWidth = cardWidth - 2 * (ContentPadding + ReviewPadding);
            var font = _turnSummary.GetThemeFont("font");
            int fontSize = 14;
            while (fontSize > 11 && _turnSummary.Text.Split('\n')
                .Any(line => font.GetStringSize(line, fontSize: fontSize).X > lineWidth))
                fontSize--;
            if (_turnSummary.GetThemeFontSize("font_size") != fontSize)
                _turnSummary.AddThemeFontSizeOverride("font_size", fontSize);
        }
        float availableHeight = Math.Max(0, bounds.Size.Y - 12);
        float contentHeight = _body.GetCombinedMinimumSize().Y + ContentPadding * 2;
        Size = new Vector2(cardWidth, Math.Min(contentHeight, availableHeight));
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

        if (!_luckyFirstGuess)
            _turnSummary.Text = "REVIEWING YOUR GUESSES…";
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
                if (!_luckyFirstGuess)
                    _turnSummary.Text = "AI REVIEW UNAVAILABLE";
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
        _playerEfficiency.Text = FormattableString.Invariant($"YOU\n{replay.PlayerBitsPerGuess:F2} bits");
        _solverEfficiency.Text = FormattableString.Invariant($"2-STEP AI\n{replay.AiBitsPerGuess:F2} bits");
        if (_luckyFirstGuess)
            return;
        _turnSummary.Text = replay.MatchedAiPace ? "Solid play! Matched AI pace."
            : replay.KeyTurn is { } turn
                ? FormattableString.Invariant($"#{turn.Turn} {turn.PlayerGuess}: {turn.WordsBefore:N0} → {turn.WordsAfter:N0} words\nAI: {turn.AiGuess} (avg ~{turn.AiExpectedWords:N1} left)")
                : "No weaker guess after #1.";
        PlaceInSidebar();
    }

    private static Label Text(string text, int fontSize, bool center = false)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        return label;
    }
}
