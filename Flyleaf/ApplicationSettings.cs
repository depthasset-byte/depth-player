using System.Windows;
using System.Windows.Controls;
using FlyleafLib;
using Flyleaf.Controls.WPF;
using FlyleafLib.MediaPlayer;
using Microsoft.Win32;

namespace Flyleaf;

/// <summary>Sample-owned settings contribution; no application types enter the reusable control.</summary>
public sealed class ApplicationSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => App.Instance.Config;

    protected override void Build()
    {
        BeginPage("프로그램");
        if (Context?.UIConfig is not { } ui) return;
        Observe(ui.Appearance); Observe(ui.PlaybackBar); Observe(ui.Queue); Observe(App.Instance.Config.Window);
        var appearance = Group("모양", () =>
        {
            var defaults = new FlyleafAppearanceOptions();
            ui.Appearance.Theme = defaults.Theme;
            ui.Appearance.Accent = defaults.Accent;
            ui.Appearance.CustomAccentColor = defaults.CustomAccentColor;
        });
        Choice(appearance, "테마", () => ui.Appearance.Theme, v => ui.Appearance.Theme = v,
            [(FlyleafTheme.Dark, "어둡게"), (FlyleafTheme.Light, "밝게"), (FlyleafTheme.System, "시스템 설정")]);
        Choice(appearance, "강조색", () => ui.Appearance.Accent, v => ui.Appearance.Accent = v,
            [(FlyleafAccent.Su, "뎁스 아쿠아 (기본)"), (FlyleafAccent.Blue, "파랑"), (FlyleafAccent.Violet, "보라"), (FlyleafAccent.Teal, "청록"),
             (FlyleafAccent.Amber, "호박색"), (FlyleafAccent.Firebrick, "적갈색"), (FlyleafAccent.Rose, "장미색"),
             (FlyleafAccent.Orange, "주황"), (FlyleafAccent.Emerald, "에메랄드"), (FlyleafAccent.Slate, "슬레이트"),
             (FlyleafAccent.Custom, "사용자 지정")]);
        var playbackBar = Group("재생 바", () =>
        {
            var defaults = new FlyleafPlaybackBarOptions();
            ui.PlaybackBar.Visibility = FlyleafVisibilityPolicy.Auto;
            ui.PlaybackBar.Design = defaults.Design;
            ui.PlaybackBar.Mode = defaults.Mode;
            ui.PlaybackBar.Floating = defaults.Floating;
            ui.PlaybackBar.ClassicFloating = defaults.ClassicFloating;
            ui.PlaybackBar.DynamicPinned = defaults.DynamicPinned;
            ui.PlaybackBar.SeekWhileDragging = true;
            ui.PlaybackBar.SeekPreview = defaults.SeekPreview;
            ui.PlaybackBar.SeekPreviewInputTypes = defaults.SeekPreviewInputTypes;
            ui.PlaybackBar.SeekPreviewSize = defaults.SeekPreviewSize;
            ui.PlaybackBar.SeekPreviewPercentage = defaults.SeekPreviewPercentage;
            ui.PlaybackBar.AutoHideDelayMilliseconds = 2800;
        });
        Choice(playbackBar, "디자인", () => ui.PlaybackBar.Design, v => ui.PlaybackBar.Design = v,
            [(FlyleafPlaybackBarDesign.Classic, "클래식"), (FlyleafPlaybackBarDesign.Modern, "모던")]);
        bool IsModern() => ui.PlaybackBar.Design == FlyleafPlaybackBarDesign.Modern;
        var modernMode = new StackPanel();
        playbackBar.Children.Add(modernMode);
        Choice(modernMode, "모던 모드", () => ui.PlaybackBar.Mode, v => ui.PlaybackBar.Mode = v,
            [(FlyleafPlaybackBarMode.Compact, "간단히"), (FlyleafPlaybackBarMode.Full, "전체"), (FlyleafPlaybackBarMode.Dynamic, "동적")]);
        RefreshWith(() => modernMode.Visibility = IsModern() ? Visibility.Visible : Visibility.Collapsed);

        Toggle(playbackBar, "떠 있는 바", "재생 바를 안쪽으로 띄우고 모서리를 둥글게 합니다.",
            () => IsModern() ? ui.PlaybackBar.Floating : ui.PlaybackBar.ClassicFloating, v =>
            {
                if (IsModern()) ui.PlaybackBar.Floating = v;
                else ui.PlaybackBar.ClassicFloating = v;
            });
        Choice(playbackBar, "표시", () => ui.PlaybackBar.Visibility, v => ui.PlaybackBar.Visibility = v,
            [(FlyleafVisibilityPolicy.Auto, "자동"), (FlyleafVisibilityPolicy.Always, "항상"), (FlyleafVisibilityPolicy.Never, "안 함")]);
        Toggle(playbackBar, "끄는 동안 탐색", "타임라인을 끄는 동안 계속 탐색합니다. 끄면 놓을 때 한 번만 탐색합니다.", () => ui.PlaybackBar.SeekWhileDragging, v => ui.PlaybackBar.SeekWhileDragging = v);
        Choice(playbackBar, "탐색 미리보기", () => ui.PlaybackBar.SeekPreview, v => ui.PlaybackBar.SeekPreview = v,
            [(FlyleafSeekPreviewMode.Disabled, "시간만"), (FlyleafSeekPreviewMode.Keyframe, "키프레임"),
                (FlyleafSeekPreviewMode.Accurate, "정확하게")]);
        CheckChoices(playbackBar, "미리보기 입력 종류", "라이브 HLS는 키프레임을 사용하며 탐색 구간이 45초보다 길어야 합니다.",
            (FlyleafSeekPreviewInputTypes type) => ui.PlaybackBar.SeekPreviewInputTypes.HasFlag(type),
            (type, enabled) => ui.PlaybackBar.SeekPreviewInputTypes = enabled
                ? ui.PlaybackBar.SeekPreviewInputTypes | type : ui.PlaybackBar.SeekPreviewInputTypes & ~type,
            (FlyleafSeekPreviewInputTypes.All, "전체"), (FlyleafSeekPreviewInputTypes.File, "파일"),
            (FlyleafSeekPreviewInputTypes.UNC, "UNC"), (FlyleafSeekPreviewInputTypes.Web, "웹"),
            (FlyleafSeekPreviewInputTypes.Live, "라이브"));
        Choice(playbackBar, "미리보기 크기", () => ui.PlaybackBar.SeekPreviewSize, v => ui.PlaybackBar.SeekPreviewSize = v,
            [(FlyleafSeekPreviewSize.Small, "작게"), (FlyleafSeekPreviewSize.Medium, "보통"),
                (FlyleafSeekPreviewSize.Large, "크게"), (FlyleafSeekPreviewSize.Custom, "사용자 지정 비율")]);
        Integer(playbackBar, "사용자 지정 미리보기 크기", "영상 화면의 %", () => ui.PlaybackBar.SeekPreviewPercentage,
            v => ui.PlaybackBar.SeekPreviewPercentage = v, 1, 100,
            canEdit: () => ui.PlaybackBar.SeekPreviewSize == FlyleafSeekPreviewSize.Custom);
        Number(playbackBar, "자동 숨김 지연", "초 · 0 = 안 함", () => ui.PlaybackBar.AutoHideDelayMilliseconds / 1000.0,
            value => ui.PlaybackBar.AutoHideDelayMilliseconds = (int)Math.Round(value * 1000), 0, 600,
            value => value > 0 && value < 0.001 ? "0 또는 0.001초 이상으로 입력하세요." : null);
        var app = App.Instance.Config;
        var queue = Group("재생목록", () => app.ConfirmUnsavedQueueChanges = true);
        Toggle(queue, "저장하지 않은 재생목록 변경 확인", "항목이 여러 개인 편집된 재생목록이나 수정된 저장 재생목록을 닫거나 바꾸기 전에 묻습니다. 모든 플레이어 창에 적용됩니다.",
            () => app.ConfirmUnsavedQueueChanges, value => app.ConfirmUnsavedQueueChanges = value);
        var downloads = Group("다운로드", () => app.DownloadFolder = FlyleafDownloadManager.DefaultDownloadFolder);
        Folder(downloads, "다운로드 폴더", () => app.DownloadFolder, value => app.DownloadFolder = value);
        var slideShow = Group("슬라이드 쇼", () => ui.Queue.SlideShowIntervalMilliseconds = 3000);
        Number(slideShow, "이미지 표시 간격", "초", () => ui.Queue.SlideShowIntervalMilliseconds / 1000.0,
            value => ui.Queue.SlideShowIntervalMilliseconds = (int)Math.Round(value * 1000), 0.1, 3600);
        var slideHelp = new System.Windows.Controls.TextBlock
        {
            Text = "다음 항목 자동 재생을 켜면 길이가 없는 이미지는 이 간격만큼 표시됩니다. 애니메이션과 영상은 끝까지 재생한 뒤 넘어갑니다.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        };
        slideHelp.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "FlyleafME.SecondaryTextBrush");
        slideShow.Children.Add(slideHelp);
        var osd = new FlyleafOSDOptionsEditor { ShowResetButton = false };
        var messages = Group("화면 표시(OSD)", osd.Reset);
        osd.SetBinding(FlyleafOSDOptionsEditor.OptionsProperty, new System.Windows.Data.Binding("Context.UIConfig.OSD") { Source = this });
        osd.PreviewRequested += (_, _) => Context?.MediaElement?.ShowOSD("화면 메시지 미리보기 · 볼륨 50%");
        messages.Children.Add(osd);
        var window = Group("창", () =>
        {
            var current = App.Instance.Config.Window;
            var defaults = new WindowOptions();
            current.KeepWindowRatioOnResize = defaults.KeepWindowRatioOnResize;
            current.Width = defaults.Width;
            current.Height = defaults.Height;
            current.Left = current.Top = null;
            Context?.MediaElement?.SetCurrentValue(FlyleafME.IsFullScreenProperty, false);
            if (Context?.MediaElement != null && System.Windows.Window.GetWindow(Context.MediaElement) is MainWindow main)
                main.ResetWindowBounds();
        });
        Toggle(window, "크기 조절 시 영상 비율 유지", "영상이 열려 있을 때 일반 플레이어 창의 크기 조절을 영상 비율에 맞춥니다.",
            () => App.Instance.Config.Window.KeepWindowRatioOnResize, v => App.Instance.Config.Window.KeepWindowRatioOnResize = v);
        MainWindow? PlayerWindow() => Context?.MediaElement is { } view ? Window.GetWindow(view) as MainWindow : null;
        var layout = Group("패널 배치", () => PlayerWindow()?.ResetPanelLayout());
        var windowOptions = App.Instance.Config.Window;
        var saveLayout = new Button { Content = "현재 배치 저장", Margin = new Thickness(8, 0, 0, 0) };
        saveLayout.SetResourceReference(StyleProperty, "FlyleafME.ButtonStyle");
        saveLayout.Click += (_, _) => Run(() => PlayerWindow()?.SaveCurrentPanelLayout());
        Choice(layout, "시작 시 패널 배치", () => windowOptions.StartupPanelLayout, value => windowOptions.StartupPanelLayout = value,
            [(StartupPanelLayoutMode.Default, "기본 배치"), (StartupPanelLayoutMode.LastUsed, "마지막 사용 배치"),
             (StartupPanelLayoutMode.Saved, "저장된 배치")], saveLayout);
        var startupOptions = App.Instance.Config.Startup;
        Observe(startupOptions);
        var startup = Group("시작", () =>
        {
            var defaults = new StartupOptions();
            startupOptions.SingleInstance = defaults.SingleInstance;
            startupOptions.KeepInTray = defaults.KeepInTray;
            startupOptions.AllowTransparency = defaults.AllowTransparency;
        });
        Toggle(startup, "하나만 실행", "나중에 실행한 것은 이미 실행 중인 프로그램으로 보냅니다. 뎁스플레이어를 다시 시작하면 적용됩니다.",
            () => startupOptions.SingleInstance, value => startupOptions.SingleInstance = value);
        Toggle(startup, "뎁스플레이어를 트레이에 유지", "마지막 플레이어 창을 닫아도 프로그램을 계속 실행합니다.",
            () => startupOptions.KeepInTray, value => startupOptions.KeepInTray = value);
        Toggle(startup, "투명 허용", "투명한 영상 너머로 바탕 화면을 보여 줍니다. 뎁스플레이어를 다시 시작하면 적용됩니다. 배경과 레터박스를 투명하게 하려면 영상 배경을 #00000000으로 설정하세요.",
            () => startupOptions.AllowTransparency, value => startupOptions.AllowTransparency = value);
        BuildEngineSettings();
        Refresh();
    }
    void BuildEngineSettings()
    {
        var engine = Engine.Config;
        var group = Group("엔진 · 모든 창", ResetEngine);
        Toggle(group, "오디오 사용 안 함", "뎁스플레이어를 다시 시작하면 적용됩니다.", () => engine.DisableAudio, value => engine.DisableAudio = value);
        var browse = new System.Windows.Controls.Button { Content = "찾아보기…", Margin = new Thickness(8, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "FlyleafME.ButtonStyle");
        void SetOutput(string value)
        {
            var output = App.NormalizeEngineLogOutput(value);
            if (engine.LogOutput != output) engine.LogOutput = output;
        }
        var outputField = TextEntry(group, "로그 출력", () => engine.LogOutput ?? "", SetOutput, browseButton: browse);
        outputField.ToolTip = "로그 파일 경로를 입력하세요. 비워 두면 출력하지 않습니다.";
        #if DEBUG
        outputField.ToolTip = "로그 파일 경로나 :console, :debug를 입력하세요. 비워 두면 출력하지 않습니다.";
        #endif
        browse.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { Title = "로그 파일 선택", DefaultExt = ".log",
                Filter = "로그 파일|*.log|모든 파일|*.*", FileName = "DepthPlayer.log" };
            if (engine.LogOutput is { Length: > 0 } output && !output.StartsWith(':'))
                dialog.FileName = output;
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                Run(() => SetOutput(dialog.FileName));
        };
        Choice(group, "로그 수준", () => engine.LogLevel, value => engine.LogLevel = value,
            Enum.GetValues<LogLevel>().Select(value => (value, value.ToString())).ToArray());
        Choice(group, "FFmpeg 로그 수준", () => engine.FFmpegLogLevel, value => engine.FFmpegLogLevel = value,
            Enum.GetValues<Flyleaf.FFmpeg.LogLevel>().Select(value => (value, value.ToString())).ToArray());
    }
    static void ResetEngine()
    {
        var engine = Engine.Config;
        var defaults = App.Instance.FactoryEngine;
        engine.DisableAudio = defaults.DisableAudio;
        engine.FFmpegPath = defaults.FFmpegPath;
        engine.FFmpegLoadProfile = defaults.FFmpegLoadProfile;
        engine.FFmpegHLSLiveSeek = defaults.FFmpegHLSLiveSeek;
        engine.FFmpegLogLevel = defaults.FFmpegLogLevel;
        engine.PluginsPath = defaults.PluginsPath;
        engine.LogLevel = defaults.LogLevel;
        engine.LogAppend = defaults.LogAppend;
        engine.LogCachedLines = defaults.LogCachedLines;
        engine.LogRollMaxFileSize = defaults.LogRollMaxFileSize;
        engine.LogRollMaxFiles = defaults.LogRollMaxFiles;
        engine.LogDateTimeFormat = defaults.LogDateTimeFormat;
        if (engine.LogOutput != defaults.LogOutput) engine.LogOutput = defaults.LogOutput;
        engine.UIRefreshInterval = defaults.UIRefreshInterval;
        engine.UIRefresh = defaults.UIRefresh;
        engine.KeepDisplayActive = defaults.KeepDisplayActive;
    }
}
