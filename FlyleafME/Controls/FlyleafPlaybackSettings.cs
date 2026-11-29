using System.Windows;
using System.Windows.Controls;
using FlyleafLib.MediaPlayer;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;

/// <summary>Playback preferences for the current player; no runtime command state.</summary>
public sealed class FlyleafPlaybackSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Playback;
    protected override void Build()
    {
        BeginPage("재생");
        if (config is not Config.PlaybackConfig c) return;
        Config Defaults() => FlyleafSettingsReset.GetDefaults(this);
        var general = Group("열기 및 탐색", () => { var defaults = Defaults().Playback; c.AutoPlay = defaults.AutoPlay; c.SeekAccurate = defaults.SeekAccurate; });
        Toggle(general, "자동 재생", "미디어를 열거나 끝에서 탐색한 뒤 자동으로 재생을 시작합니다.", () => c.AutoPlay, v => c.AutoPlay = v);
        Toggle(general, "정확한 탐색", "이후 탐색부터 적용됩니다. 요청한 영상 위치까지 디코딩합니다.", () => c.SeekAccurate, v => c.SeekAccurate = v);
        var d = player!.Config.Demuxer; Observe(d);
        FlyleafDurationRangeEditor? bufferRange = null;
        var buffering = Group("버퍼링", () =>
        {
            var defaults = Defaults();
            d.BufferDuration = defaults.Demuxer.BufferDuration; c.MinBufferDuration = defaults.Playback.MinBufferDuration;
            bufferRange?.RefreshValues(true);
        });
        bufferRange = new(() => (c.MinBufferDuration / (double)TimeSpan.TicksPerSecond, d.BufferDuration / (double)TimeSpan.TicksPerSecond),
            (minimum, maximum) => { d.BufferDuration = Ticks(maximum); c.MinBufferDuration = Ticks(minimum); }, action => Run(action));
        buffering.Children.Add(bufferRange); RefreshWith(() => bufferRange.RefreshValues());
        buffering.Children.Add(Text("최소값만큼 버퍼가 차면 재생을 시작하거나 재개하며, 최대값은 버퍼링할 미디어의 상한입니다. 라이브 지연 제어가 이 범위를 다시 조정할 수 있습니다.", true));
        var steps = Group("탐색 및 재생 속도 간격", () =>
        {
            var defaults = Defaults().Playback;
            c.SeekOffset = defaults.SeekOffset; c.SeekOffset2 = defaults.SeekOffset2; c.SeekOffset3 = defaults.SeekOffset3;
            c.SpeedOffset = defaults.SpeedOffset; c.SpeedOffset2 = defaults.SpeedOffset2;
        });
        steps.Children.Add(Text("탐색 및 재생 속도 동작에 쓰이는 간격입니다. 키보드·마우스 할당은 단축키에서 설정합니다.", true));
        Duration(steps, "탐색 간격", "초", () => c.SeekOffset, v => c.SeekOffset = v, positive: true);
        Duration(steps, "탐색 간격 2", "초", () => c.SeekOffset2, v => c.SeekOffset2 = v, positive: true);
        Duration(steps, "탐색 간격 3", "초", () => c.SeekOffset3, v => c.SeekOffset3 = v, positive: true);
        Number(steps, "재생 속도 간격", "×", () => c.SpeedOffset, v => c.SpeedOffset = v, 0.001, 15.875);
        Number(steps, "재생 속도 간격 2", "×", () => c.SpeedOffset2, v => c.SpeedOffset2 = v, 0.001, 15.875);
        var capture = Group("스크린샷 및 녹화", () =>
        {
            var defaults = Defaults().Playback;
            c.FolderSnapshots = defaults.FolderSnapshots; c.FolderRecordings = defaults.FolderRecordings;
            c.SnapshotFormat = defaults.SnapshotFormat;
        });
        Folder(capture, "스크린샷 폴더", () => c.FolderSnapshots, v => c.FolderSnapshots = v);
        Choice(capture, "스크린샷 형식", () => c.SnapshotFormat, v => c.SnapshotFormat = v,
            [("bmp", "BMP"), ("png", "PNG"), ("jpg", "JPEG"), ("jpeg", "JPEG (.jpeg)")]);
        Folder(capture, "녹화 폴더", () => c.FolderRecordings, v => c.FolderRecordings = v);
        capture.Children.Add(Text("출력 파일 이름을 지정하지 않았을 때 사용됩니다. 저장 대화 상자에서 다른 위치와 형식을 고를 수 있습니다.", true));
        var advancedBody = new StackPanel();
        var advanced = new Expander { Header = Text("고급"), Content = advancedBody, Margin = new Thickness(0, 22, 0, 0) };
        advanced.SetResourceReference(Control.ForegroundProperty, "FlyleafME.TextBrush");
        Children.Add(advanced);
        // Do not offer an opaque blanket reset: MaxLatency=0 resets runtime speed in the core.
        var latency = Group("라이브 지연", null, advancedBody);
        Toggle(latency, "지연 없음", "라이브 영상 전용입니다. 재생 중이면 잠깐 재생을 다시 시작합니다. 다음에 영상 디코더를 열 때의 저지연 설정도 함께 바뀝니다.", () => c.ZeroLatency, v => c.ZeroLatency = v, background: true);
        var latencyRange = new FlyleafDurationRangeEditor(
            () => (c.MinLatency / (double)TimeSpan.TicksPerSecond, c.MaxLatency / (double)TimeSpan.TicksPerSecond),
            (minimum, maximum) => { if (c.MaxLatency != Ticks(maximum)) c.MaxLatency = Ticks(maximum); c.MinLatency = Ticks(minimum); },
            action => Run(action), maximumOff: true);
        latency.Children.Add(latencyRange); RefreshWith(() => latencyRange.RefreshValues());
        Duration(latency, "속도 변경 간격", "초", () => c.LatencySpeedChangeInterval, v => c.LatencySpeedChangeInterval = v, positive: true);
        latency.Children.Add(Text("최대 지연을 설정하면 따라잡기 속도가 켜지며, 디먹서 버퍼가 커지고 최소 버퍼가 줄어들 수 있습니다. 끄면 재생 속도가 1×로 돌아갑니다. 다음에 영상 디코더를 열 때의 저지연 설정도 바뀌며, '지연 없음'도 같은 설정을 씁니다. 버퍼 변경은 자동으로 되돌려지지 않습니다.", true));
        var performance = Group("스케줄링 및 시간 표시", () => { var defaults = Defaults().Playback; c.ThreadPriority = defaults.ThreadPriority; c.UICurTime = defaults.UICurTime; }, advancedBody);
        Choice(performance, "재생 스레드 우선순위", () => c.ThreadPriority, v => c.ThreadPriority = v,
            Enum.GetValues<ThreadPriority>().Select(v => (v, v switch { ThreadPriority.Lowest => "가장 낮음", ThreadPriority.BelowNormal => "낮음", ThreadPriority.Normal => "보통", ThreadPriority.AboveNormal => "높음", ThreadPriority.Highest => "가장 높음", _ => v.ToString() })).ToArray());
        performance.Children.Add(Text("다음 재생 스레드가 시작될 때 적용됩니다. 바꿔도 재생이 다시 시작되지는 않습니다.", true));
        Choice(performance, "위치 갱신 주기", () => c.UICurTime, v => c.UICurTime = v,
            [(UIRefreshType.PerFrame, "매 프레임"), (UIRefreshType.PerFrameSecond, "미디어 1초마다 (프레임 기준)"),
             (UIRefreshType.PerUIRefreshInterval, "엔진 UI 갱신 간격마다"), (UIRefreshType.PerUISecond, "미디어 1초마다 (UI 기준)")]);
        performance.Children.Add(Text("재생 중에 적용됩니다. 매 프레임 갱신은 UI 부하를 늘릴 수 있습니다.", true));
        Refresh();
    }
    static long Ticks(double seconds) => (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
}
