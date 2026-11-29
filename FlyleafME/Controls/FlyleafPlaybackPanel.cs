using System.ComponentModel;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FlyleafLib.MediaFramework.MediaDemuxer;
using FlyleafLib.MediaPlayer;
using Microsoft.Win32;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;

/// <summary>Current-player transport, precision playback and capture controls.</summary>
public sealed class FlyleafPlaybackPanel : StackPanel
{
    public static readonly DependencyProperty ContextProperty = DependencyProperty.Register(
        nameof(Context), typeof(FlyleafPanelContext), typeof(FlyleafPlaybackPanel),
        new PropertyMetadata(null, (d, _) => { if (((FlyleafPlaybackPanel)d).IsLoaded) ((FlyleafPlaybackPanel)d).Attach(); }));
    public FlyleafPanelContext? Context { get => (FlyleafPanelContext?)GetValue(ContextProperty); set => SetValue(ContextProperty, value); }

    readonly TextBlock position = Text("열린 미디어 없음", true);
    readonly TextBlock feedback = Text("", true);
    readonly Button play = Button("재생");
    readonly Button stop = Button("정지");
    readonly Button backward = Button("뒤로 탐색");
    readonly Button forward = Button("앞으로 탐색");
    readonly TextBox jump = Input("00:00:00");
    readonly Button jumpButton = Button("이동");
    readonly TextBox speed = Input("1");
    readonly Button speedSet = Button("적용");
    readonly ComboBox speedPresets = new() { Width = 96, ToolTip = "자주 쓰는 재생 속도 배율" };
    readonly CheckBox repeat = new() { Content = "현재 항목 반복" };
    readonly CheckBox reverse = new() { Content = "영상 역재생" };
    readonly Button previousFrame = Button("이전 프레임");
    readonly Button nextFrame = Button("다음 프레임");
    readonly StackPanel chapters = new();
    readonly TextBlock noChapters = Text("이 미디어에는 챕터가 없습니다.", true);
    readonly Button record = Button("녹화 시작…");
    readonly Button snapshot = Button("스크린샷 저장…");
    readonly List<Demuxer.Chapter> shownChapters = [];
    FlyleafPanelContext? observedContext;
    Player? player;
    IDisposable? speedActivity;
    double? shownSpeed;
    long shownPositionSecond = -1;
    bool refreshQueued, busy, refreshing;

    public FlyleafPlaybackPanel()
    {
        repeat.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
        reverse.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
        reverse.Margin = new Thickness(0, 10, 0, 0);
        Children.Add(feedback);
        Children.Add(Section("재생 제어", Row(play, stop), position, Row(backward, forward),
            Text("시간으로 이동 · hh:mm:ss", true), Row(jump, jumpButton)));
        var multiplier = Text("배율 (0.125–16×)", true);
        multiplier.Margin = new Thickness(0);
        AutomationProperties.SetLabeledBy(speed, multiplier);
        AutomationProperties.SetName(speedPresets, "자주 쓰는 재생 속도");
        speedPresets.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        speedPresets.Items.Add(new ComboBoxItem { Content = "프리셋", IsEnabled = false });
        foreach (var rate in FlyleafPlaybackActions.SpeedPresets)
            speedPresets.Items.Add(new ComboBoxItem { Content = $"{SpeedText(rate)}×", Tag = rate });
        speedPresets.SelectedIndex = 0;
        Children.Add(Section("재생 속도", multiplier, Row(speed, speedSet, speedPresets)));
        Children.Add(Section("재생 모드", repeat, reverse));
        Children.Add(Section("프레임 단위 이동", Row(previousFrame, nextFrame)));
        Children.Add(Section("챕터", noChapters, new ScrollViewer { Content = chapters, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));
        Children.Add(Section("캡처", Row(record, snapshot)));
        play.Click += (_, _) => Run(p => { p.TogglePlayPause(); return null; });
        stop.Click += (_, _) => Run(p => { p.Stop(); return null; });
        backward.Click += (_, _) => Run(p => { if (FlyleafPlaybackActions.CanSeek(p)) p.SeekBackward(); return null; });
        forward.Click += (_, _) => Run(p => { if (FlyleafPlaybackActions.CanSeek(p)) p.SeekForward(); return null; });
        jumpButton.Click += (_, _) => Jump();
        jump.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Jump(); e.Handled = true; } };
        speedSet.Click += (_, _) => SetSpeed();
        speed.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SetSpeed(); e.Handled = true; } };
        speedPresets.SelectionChanged += (_, _) =>
        {
            if (speedPresets.SelectedItem is not ComboBoxItem { Tag: double rate }) return;
            speedPresets.SelectedIndex = 0;
            ApplySpeed(rate);
        };
        speedPresets.DropDownOpened += (_, _) => speedActivity = FlyleafPopupActivity.Hold(player);
        speedPresets.DropDownClosed += (_, _) =>
        {
            speedActivity?.Dispose();
            speedActivity = null;
        };
        repeat.Click += (_, _) => { if (!refreshing && player is { IsDisposed: false } target) target.LoopPlayback = repeat.IsChecked == true; };
        reverse.Click += (_, _) =>
        {
            if (refreshing) return;
            var value = reverse.IsChecked == true;
            Run(p => { if (!value || FlyleafPlaybackActions.CanReverse(p)) p.ReversePlayback = value; return null; });
        };
        previousFrame.Click += (_, _) => Run(p => { if (FlyleafPlaybackActions.CanStep(p)) p.ShowFramePrev(); return null; });
        nextFrame.Click += (_, _) => Run(p => { if (FlyleafPlaybackActions.CanStep(p)) p.ShowFrameNext(); return null; });
        record.Click += (_, _) => Record();
        snapshot.Click += (_, _) => Snapshot();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    static TextBox Input(string value)
    {
        var input = new TextBox { Text = value, MinWidth = 55, VerticalContentAlignment = VerticalAlignment.Center };
        input.SetResourceReference(StyleProperty, "FlyleafME.InputStyle");
        return input;
    }
    static Grid Row(params FrameworkElement[] controls)
    {
        var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        for (var i = 0; i < controls.Length; i++)
        {
            row.ColumnDefinitions.Add(new() { Width = controls[i] is TextBox || controls.Length == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            if (i > 0) controls[i].Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(controls[i], i); row.Children.Add(controls[i]);
        }
        return row;
    }
    void Attach()
    {
        Detach(); observedContext = Context;
        if (observedContext != null) observedContext.PropertyChanged += ContextChanged;
        AttachPlayer();
    }
    void Detach()
    {
        if (observedContext != null) observedContext.PropertyChanged -= ContextChanged;
        observedContext = null; DetachPlayer();
    }
    void ContextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(player, observedContext?.Player)) AttachPlayer();
    }
    void DetachPlayer()
    {
        speedPresets.IsDropDownOpen = false;
        shownSpeed = null;
        if (player != null)
        {
            player.PropertyChanged -= PlayerChanged;
            player.Video.PropertyChanged -= VideoChanged;
        }
        player = null;
    }
    void AttachPlayer()
    {
        DetachPlayer(); player = observedContext?.Player;
        if (player != null)
        {
            player.PropertyChanged += PlayerChanged;
            player.Video.PropertyChanged += VideoChanged;
        }
        shownChapters.Clear(); chapters.Children.Clear(); feedback.Text = "";
        jump.Text = "00:00:00"; Refresh();
    }
    void PlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Player.CurTime))
        {
            if (Dispatcher.CheckAccess())
            {
                if (IsLoaded && ReferenceEquals(sender, player)) RefreshPosition(timeOnly: true);
            }
            else Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded && ReferenceEquals(sender, player)) RefreshPosition(timeOnly: true);
            }));
            return;
        }
        if (e.PropertyName is nameof(Player.Status) or nameof(Player.CanPlay) or nameof(Player.IsPlaying) or nameof(Player.IsDisposed)
            or nameof(Player.Speed) or nameof(Player.ReversePlayback) or nameof(Player.LoopPlayback) or nameof(Player.IsRecording)
            or nameof(Player.Chapters) or nameof(Player.Duration) or nameof(Player.IsLive)) QueueRefresh();
    }
    void VideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Video.IsOpened)) QueueRefresh();
    }
    void QueueRefresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(QueueRefresh)); return; }
        if (refreshQueued) return;
        refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() => { refreshQueued = false; if (IsLoaded) Refresh(); }));
    }
    static string Time(long ticks) => TimeSpan.FromTicks(Math.Max(0, ticks)).ToString(ticks >= TimeSpan.TicksPerDay ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss", CultureInfo.InvariantCulture);
    void RefreshPosition(bool timeOnly = false)
    {
        var target = player;
        var playable = target is { IsDisposed: false, CanPlay: true };
        var ticks = playable ? Math.Max(0, target!.CurTime) : 0;
        var seconds = playable ? ticks / TimeSpan.TicksPerSecond : -1;
        if (timeOnly && seconds == shownPositionSecond) return;
        shownPositionSecond = seconds;
        position.Text = playable
            ? $"{Time(ticks)} / {Time(target!.Duration)}{(target.IsLive ? " · 라이브" : "")}" : "재생할 수 있는 미디어 없음";
    }
    void Refresh()
    {
        refreshing = true;
        var available = player is { IsDisposed: false };
        var playable = FlyleafPlaybackActions.CanPlay(player) && !busy;
        play.IsEnabled = playable; play.Content = player?.IsPlaying == true ? "일시정지" : "재생";
        stop.IsEnabled = playable && player?.Status != Status.Stopped;
        backward.IsEnabled = forward.IsEnabled = jump.IsEnabled = jumpButton.IsEnabled = FlyleafPlaybackActions.CanSeek(player) && !busy;
        speed.IsEnabled = speedSet.IsEnabled = speedPresets.IsEnabled = playable;
        var rate = available ? player!.Speed : 1;
        if (shownSpeed != rate)
        {
            shownSpeed = rate;
            speed.Text = SpeedText(rate);
        }
        repeat.IsEnabled = available && !busy; repeat.IsChecked = available && player!.LoopPlayback;
        reverse.IsEnabled = !busy && (FlyleafPlaybackActions.CanReverse(player) || available && player!.ReversePlayback);
        reverse.IsChecked = available && player!.ReversePlayback;
        previousFrame.IsEnabled = nextFrame.IsEnabled = FlyleafPlaybackActions.CanStep(player) && !busy;
        record.IsEnabled = !busy && (playable || available && player!.IsRecording);
        record.Content = available && player!.IsRecording ? "녹화 중지" : "녹화 시작…";
        snapshot.IsEnabled = playable && player!.Video.IsOpened && player.Renderer != null;
        chapters.IsEnabled = playable;
        RefreshPosition(); RefreshChapters(); refreshing = false;
    }
    void RefreshChapters()
    {
        var current = player is { IsDisposed: false } ? player.Chapters?.ToArray() ?? [] : [];
        noChapters.Visibility = current.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (shownChapters.SequenceEqual(current)) return;
        chapters.Children.Clear(); shownChapters.Clear(); shownChapters.AddRange(current);
        foreach (var chapter in current)
        {
            var button = Button("");
            button.Content = new TextBlock { Text = $"{Time(chapter.StartTime)} · {chapter.Title}", TextWrapping = TextWrapping.Wrap };
            button.Margin = new Thickness(0, 4, 0, 0);
            button.Click += (_, _) => Run(p => { if (p.Chapters.Contains(chapter)) p.SeekToChapter(chapter); return null; });
            chapters.Children.Add(button);
        }
    }
    static string SpeedText(double rate) => rate.ToString("0.###", CultureInfo.CurrentCulture);

    void SetSpeed()
    {
        if (!(double.TryParse(speed.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var rate)
            || double.TryParse(speed.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out rate))
            || !double.IsFinite(rate) || rate < 0.125 || rate > 16)
        {
            feedback.Text = "0.125에서 16 사이의 배율을 입력하세요.";
            return;
        }
        ApplySpeed(rate);
    }
    void ApplySpeed(double rate)
    {
        if (busy || !FlyleafPlaybackActions.CanPlay(player)) return;
        if (shownSpeed == Math.Round(rate, 3)) speed.Text = SpeedText(shownSpeed.Value);
        Run(p => { p.Speed = rate; return null; });
    }
    void Jump()
    {
        if (!FlyleafPlaybackActions.CanSeek(player)) return;
        if (!TimeSpan.TryParseExact(jump.Text, [@"h\:mm\:ss", @"hh\:mm\:ss", @"d\.hh\:mm\:ss"], CultureInfo.InvariantCulture, out var time)
            || time < TimeSpan.Zero || time.Ticks > player!.Duration || time.TotalMilliseconds > int.MaxValue)
        { feedback.Text = "미디어 길이 안의 시간을 입력하세요 (예: 00:12:30)."; return; }
        var milliseconds = (int)time.TotalMilliseconds;
        Run(p => { if (p.Config.Playback.SeekAccurate) p.SeekAccurate(milliseconds); else p.Seek(milliseconds, time.Ticks > p.CurTime); return null; });
    }
    async void Run(Func<Player, string?> action)
    {
        if (busy || player is not { IsDisposed: false } target) return;
        var source = target.Playlist.Selected;
        busy = true; feedback.Text = ""; Refresh();
        using var hold = FlyleafPopupActivity.Hold(target);
        try
        {
            var result = await Task.Run(() => target.IsDisposed || !ReferenceEquals(player, target) || !ReferenceEquals(source, target.Playlist.Selected) ? null : action(target));
            if (IsLoaded && ReferenceEquals(player, target) && ReferenceEquals(source, target.Playlist.Selected)) feedback.Text = result ?? "";
        }
        catch (Exception ex) { if (IsLoaded && ReferenceEquals(player, target)) feedback.Text = ex.Message; }
        finally { busy = false; if (IsLoaded) Refresh(); }
    }
    void Record()
    {
        if (player is not { IsDisposed: false } target) return;
        if (target.IsRecording) { Run(p => { p.StopRecording(); return p.IsRecording ? "녹화를 중지할 수 없습니다." : "녹화를 중지했습니다."; }); return; }
        if (!target.CanPlay) return;
        var source = target.Playlist.Selected;
        var extension = target.MainDemuxer.Extension;
        if (string.IsNullOrEmpty(extension)) extension = "mkv";
        var dialog = new SaveFileDialog { Title = "미디어 녹화", Filter = $"미디어 녹화 파일|*.{extension}|모든 파일|*.*", FileName = "Recording", DefaultExt = "." + extension, InitialDirectory = target.Config.Playback.FolderRecordings };
        using var hold = FlyleafPopupActivity.Hold(target);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || !ReferenceEquals(player, target) || target.IsDisposed || !ReferenceEquals(source, target.Playlist.Selected)) return;
        var path = dialog.FileName;
        Run(p => { var filename = path; p.StartRecording(ref filename, useRecommendedExtension: false); return p.IsRecording ? $"녹화 중: {filename}" : "녹화를 시작할 수 없습니다."; });
    }
    void Snapshot()
    {
        if (player is not { IsDisposed: false, CanPlay: true } target || !target.Video.IsOpened) return;
        var source = target.Playlist.Selected;
        var preferredFormat = target.Config.Playback.SnapshotFormat?.ToLowerInvariant();
        var filterIndex = preferredFormat switch { "jpg" or "jpeg" => 2, "bmp" => 3, _ => 1 };
        var defaultExtension = filterIndex switch { 2 => ".jpg", 3 => ".bmp", _ => ".png" };
        var dialog = new SaveFileDialog { Title = "스크린샷 저장", Filter = "PNG 이미지|*.png|JPEG 이미지|*.jpg|비트맵 이미지|*.bmp", FilterIndex = filterIndex, DefaultExt = defaultExtension, FileName = "Snapshot", InitialDirectory = target.Config.Playback.FolderSnapshots };
        using var hold = FlyleafPopupActivity.Hold(target);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || !ReferenceEquals(player, target) || target.IsDisposed || !ReferenceEquals(source, target.Playlist.Selected)) return;
        var filename = dialog.FileName;
        var format = Path.GetExtension(filename).ToLowerInvariant() switch { ".png" => ImageFormat.Png, ".jpg" or ".jpeg" => ImageFormat.Jpeg, ".bmp" => ImageFormat.Bmp, _ => null };
        if (format == null) { feedback.Text = "PNG, JPEG 또는 BMP 파일 이름을 지정하세요."; return; }
        Run(p =>
        {
            p.TakeSnapshotToFile(filename);
            return null;
        });
    }
}
