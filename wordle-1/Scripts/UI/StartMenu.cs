using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WordleResearch.Core;

namespace WordleResearch.UI;

public partial class StartMenu : Control
{
    private CancellationTokenSource _benchmark;
    private Label _benchmarkStatus;
    private Tween _benchmarkNotice;

    public override void _Ready()
    {
        Theme = CreamTheme.Create();
        GetNode<ColorRect>("Background").Color = CreamTheme.Background;
        var modes = GetNode<HBoxContainer>("%BoardCount");
        int selected = GameConfig.BoardCount;
        foreach (int count in GameConfig.BoardCounts)
        {
            var button = new TactileButton
            {
                Text = count.ToString(), CustomMinimumSize = new Vector2(0, 44),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            button.Pressed += () =>
            {
                selected = count;
                foreach (TactileButton mode in modes.GetChildren())
                    SetModePalette(mode, mode == button);
            };
            SetModePalette(button, count == selected);
            modes.AddChild(button);
        }
        var ai = GetNode<CheckButton>("%AiAssist");
        ai.ButtonPressed = GameConfig.EnableAiAssist;
        GetNode<Button>("%Play").Pressed += () =>
        {
            GameConfig.BoardCount = selected;
            GameConfig.EnableAiAssist = ai.ButtonPressed;
            GetTree().ChangeSceneToFile("res://Scenes/game.tscn");
        };
        GetNode<Button>("%Quit").Pressed += () => GetTree().Quit();
    }

    public override void _Input(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F9 })
            return;
        GetViewport().SetInputAsHandled();
        if (_benchmark == null)
            RunBenchmark();
    }

    public override void _ExitTree() => _benchmark?.Cancel();

    private async void RunBenchmark()
    {
        using var request = new CancellationTokenSource();
        _benchmark = request;
        var token = request.Token;
        _benchmarkNotice?.Kill();
        var status = _benchmarkStatus ??= CreateBenchmarkStatus();
        status.Text = "PREPARING BENCHMARK…";
        status.Show();
        string finalStatus = null;
        try
        {
            var repository = WordRepository.LoadShared();
            string documents = System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(documents))
                throw new DirectoryNotFoundException("The Documents folder could not be located.");
            string directory = Path.Combine(documents, "CSV");

            // Progress captures Godot's main-thread context; background code never updates nodes.
            var progress = new Progress<BenchmarkProgress>(update =>
            {
                if (_benchmark == request && !token.IsCancellationRequested && IsInstanceValid(this) && IsInsideTree())
                    status.Text = $"RUNNING BENCHMARK… {update.Completed:N0} / {update.Total:N0}";
            });
            await GameController.AnalysisGate.WaitAsync(token);
            try
            {
                await Task.Run(() =>
                {
                    var report = AutoBenchmark.Run(repository, AutoBenchmark.DefaultModes,
                        AutoBenchmark.DefaultSeed, progress, token);
                    report.WriteCsv(directory, token);
                }, token);
            }
            finally
            {
                GameController.AnalysisGate.Release();
            }
            token.ThrowIfCancellationRequested();
            GD.Print($"Benchmark CSV files saved to: {directory}");
            finalStatus = @"Saved to Documents\CSV";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            GD.PushError($"Benchmark failed: {exception}");
            finalStatus = "BENCHMARK FAILED · SEE OUTPUT";
        }
        finally
        {
            _benchmark = null;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                if (finalStatus != null)
                {
                    status.Text = finalStatus;
                    _benchmarkNotice = status.CreateTween();
                    _benchmarkNotice.TweenInterval(2);
                    _benchmarkNotice.TweenCallback(Callable.From(() =>
                    {
                        if (_benchmark == null)
                            status.Hide();
                    }));
                }
                else
                    status.Hide();
            }
        }
    }

    private Label CreateBenchmarkStatus()
    {
        var label = new Label
        {
            Name = "BenchmarkStatus", MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center, Modulate = new Color(1, 1, 1, 0.75f)
        };
        AddChild(label);
        label.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        label.OffsetTop = -56;
        label.OffsetBottom = -26;
        return label;
    }

    private static void SetModePalette(TactileButton button, bool selected)
    {
        var fill = selected ? CreamTheme.Peach : CreamTheme.Sakura;
        button.SetPalette(fill, fill.Darkened(0.06f));
    }
}
