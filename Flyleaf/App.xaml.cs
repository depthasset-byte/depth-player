using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using FlyleafLib;
using Flyleaf.Controls.WPF;

namespace Flyleaf;

public partial class App : Application
{
    public static App Instance => (App)Current;
    public static string DisplayTitle { get; } = $"뎁스플레이어 {typeof(App).Assembly.GetName().Version!.ToString(3)}";
    public AppConfig Config => store.Application;
    static readonly string AppDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DepthPlayer");
    public string SettingsDirectory => AppDataDirectory;
    ConfigStore store = null!;
    MainWindow? activePlayerWindow;
    /// <summary>Su: 트레이 아이콘이 있는지 (X로 닫을 때 트레이로 숨길지 판단)</summary>
    internal bool HasTray => tray != null && !exiting;

    // Su: Windows를 끄거나 로그아웃할 때는 트레이로 숨기지 말고 정말 닫기
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        exiting = true;
        base.OnSessionEnding(e);
    }
    SingleInstance? instance;
    TrayIcon? tray;
    bool initialized;
    TaskCompletionSource? trayCloseCompletion;
    volatile bool exiting;
    internal PlayerProfiles Profiles => store.Profiles;
    internal EngineConfig FactoryEngine { get; private set; } = null!;
    internal bool UseTransparentWindows { get; private set; }
    FlyleafDownloadManager? downloads;
    internal FlyleafDownloadManager Downloads
    {
        get
        {
            if (downloads != null) return downloads;
            var manager = new FlyleafDownloadManager { Concurrency = Config.DownloadConcurrency, DownloadFolder = Config.DownloadFolder };
            manager.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FlyleafDownloadManager.Concurrency)) Config.DownloadConcurrency = manager.Concurrency;
            };
            Config.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppConfig.DownloadFolder)) manager.DownloadFolder = Config.DownloadFolder;
            };
            return downloads = manager;
        }
    }
    internal bool IsExiting => exiting;

    internal async Task<bool> ConfirmStopDownloadsAsync(Window? owner = null)
    {
        if (downloads?.HasPending != true) return true;
        const string message = "진행 중이거나 대기 중이거나 예약된 다운로드가 있습니다. 중지하고 종료할까요? 예약된 녹화는 취소되며 받던 파일은 그대로 남습니다.";
        var answer = owner != null ? MessageBox.Show(owner, message, "다운로드", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            : MessageBox.Show(message, "다운로드", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return false;
        await downloads.StopAllAsync();
        return !downloads.HasPending;
    }

    internal MainWindow OpenWindow(MainWindow? source = null, bool restoreVfxMode = true)
    {
        var window = CreatePlayerWindow(source);
        if (restoreVfxMode && Config.Startup.LastUsedVfxMode) window.OpenVfxDirect([]);
        else window.Show();
        return window;
    }

    MainWindow CreatePlayerWindow(MainWindow? source)
    {
        source?.CaptureProfile();
        source?.CaptureWindowDefaults();
        var settings = Config.Window;
        var panelLayout = (settings.StartupPanelLayout == StartupPanelLayoutMode.LastUsed ? source?.CapturePanelLayout() : null)
            ?? settings.GetStartupPanelLayout();
        var window = new MainWindow(source?.Profile.Id, panelLayout);
        if (source != null)
        {
            window.Topmost = source.Topmost;
            window.Player.Audio.Volume = Math.Min(source.Player.Audio.Volume, window.Player.Config.Audio.VolumeMax);
            window.OffsetFrom(source);
        }
        return window;
    }

    internal void RememberVfxMode(bool enabled)
    {
        if (Config.Startup.LastUsedVfxMode == enabled) return;
        Config.Startup.LastUsedVfxMode = enabled;
        try { store.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning(ex.ToString());
        }
    }

    internal void ActivatePlayerWindow(MainWindow window)
    {
        if (activePlayerWindow == window) return;
        activePlayerWindow?.CaptureProfile();
        activePlayerWindow?.CapturePanelLayout();
        activePlayerWindow = window;
        RefreshTrayAppearance(window);
    }

    internal void PlayerWindowClosed(MainWindow window)
    {
        if (activePlayerWindow == window) activePlayerWindow = null;
    }

    internal void RefreshTrayAppearance(MainWindow window)
    {
        if (window == activePlayerWindow) tray?.ApplyAppearance(window.Profile.Presentation.Appearance);
    }

    void StartupOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StartupOptions.KeepInTray)) UpdateTray();
    }

    void UpdateTray()
    {
        if (Config.Startup.KeepInTray)
        {
            tray ??= new TrayIcon(
                () => Dispatcher.BeginInvoke(new Action(() => OpenLaunch(new([], false, false)))),
                () => Dispatcher.BeginInvoke(new Action(() => CloseTrayWindows(exit: false))),
                () => Dispatcher.BeginInvoke(new Action(() => CloseTrayWindows(exit: true))),
                () => Dispatcher.BeginInvoke(new Action(OpenDownloadsFromTray)));
            tray.ApplyAppearance(activePlayerWindow?.Profile.Presentation.Appearance ?? Profiles.SelectedPresentation.Appearance);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        else
        {
            tray?.Dispose();
            tray = null;
            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }
    }

    async void OpenDownloadsFromTray()
    {
        while (trayCloseCompletion != null) await trayCloseCompletion.Task;
        if (exiting) return;
        var target = activePlayerWindow is { IsVfxModeActive: false, HasPendingVfxRestore: false } videoWindow ? videoWindow
            : Windows.OfType<MainWindow>().LastOrDefault(window => !window.IsVfxModeActive && !window.HasPendingVfxRestore)
                ?? OpenWindow(restoreVfxMode: false);
        target.ActivateFromTray();
        target.ShowDownloads();
    }

    async void CloseTrayWindows(bool exit)
    {
        if (trayCloseCompletion != null) return;
        var completion = trayCloseCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (exit) exiting = true;
        bool shutdown = false;
        try
        {
            if (exit && !await ConfirmStopDownloadsAsync(activePlayerWindow)) return;
            foreach (var window in Windows.OfType<MainWindow>().ToArray())
                if (!await window.CloseFromTrayAsync()) return;
            if (exit)
            {
                shutdown = true;
                Shutdown();
            }
        }
        finally
        {
            if (exit && !shutdown) exiting = false;
            trayCloseCompletion = null;
            completion.SetResult();
        }
    }

    bool QueueLaunch(LaunchRequest request)
    {
        if (exiting || Dispatcher.HasShutdownStarted) return false;
        Dispatcher.BeginInvoke(new Action(() => OpenLaunch(request)));
        return true;
    }

    async void OpenLaunch(LaunchRequest request)
    {
        while (trayCloseCompletion != null) await trayCloseCompletion.Task;
        if (exiting) return;
        if (request.StartMinimized && request.Inputs.Length == 0 && tray != null) return;
        var available = Windows.OfType<MainWindow>().ToArray();
        var previous = activePlayerWindow ?? available.LastOrDefault();
        var videoWindows = available.Where(window => !window.IsVfxModeActive && !window.HasPendingVfxRestore).ToArray();
        var previousVideo = previous is { IsVfxModeActive: false, HasPendingVfxRestore: false } ? previous : videoWindows.LastOrDefault();
        var target = request.NewWindow ? null : request.Inputs.Length > 0
            ? videoWindows.FirstOrDefault(window => !window.Player.IsPlaying) ?? previousVideo
            : previous;
        bool opensSubtitle = request.Inputs is [var input] && Utils.ExtensionsSubtitles.Contains(Utils.GetUrlExtention(input));
        if (!request.NewWindow && opensSubtitle)
            target = previousVideo is { Player.Video.IsOpened: true } ? previousVideo
                : videoWindows.FirstOrDefault(window => window.Player.Video.IsOpened) ?? previousVideo;
        bool opensMedia = request.Inputs.Length > 0;
        if (target == null && !request.NewWindow && !opensSubtitle && previous is { HasPendingVfxRestore: true, IsVfxModeActive: false })
            target = previous;
        bool created = target == null;
        target ??= CreatePlayerWindow(request.NewWindow ? previous : null);
        if (request.StartMinimized && !opensMedia)
        {
            target.WindowState = WindowState.Minimized;
            if (created)
            {
                target.Show();
                if (Config.Startup.LastUsedVfxMode) target.RequestVfxRestore();
            }
            return;
        }
        if (!opensSubtitle && (target.HasPendingVfxRestore || (created && Config.Startup.LastUsedVfxMode)))
        {
            target.OpenVfxDirect(request.Inputs);
            return;
        }
        if (created) target.Show();
        target.ActivateFromTray();
        if (opensMedia) await target.OpenLaunchInputsAsync(request.Inputs);
    }

    static Config CreateDefaultPlayerConfig()
    {
        var config = new Config();
        config.Demuxer.FormatOpt            = DefaultFormatOpt();
        config.Demuxer.AudioFormatOpt       = DefaultFormatOpt();
        config.Demuxer.SubtitlesFormatOpt   = DefaultFormatOpt();
        config.Playback.KeyBindings         = FlyleafME.CreateDefaultKeybindings();
        return config;
    }

    static Dictionary<string, string> DefaultFormatOpt()
    {
        var opts = FlyleafLib.Config.DemuxerConfig.DefaultFormatOpt();

        opts["probesize"]           = $"{50L * 1024 * 1024}";
        opts["analyzeduration"]     = $"{TimeSpan.FromSeconds(10).TotalMicroseconds}";
        opts["extension_picky"]     = "0";
        opts["rtsp_transport"]      = "tcp";

        // HLS
        opts["http_persistent"]     = "0"; // Temp fix for FFmpeg bug crash https://code.ffmpeg.org/FFmpeg/FFmpeg/issues/23798

        return opts;
    }

    internal static EngineConfig CreateDefaultEngineConfig() => new()
    {
        FFmpegHLSLiveSeek = true,
    };

    internal static string NormalizeEngineLogOutput(string? value)
    {
        var output = value?.Trim() ?? "";
        if (output.Length == 0 || output == ":custom") return output;
        #if DEBUG
        if (output is ":debug" or ":console") return output;
        #endif
        if (output.StartsWith(':'))
            throw new ArgumentException("로그 파일 경로를 입력하세요. :console과 :debug는 DEBUG 빌드에서만 쓸 수 있습니다.");

        var path = Path.GetFullPath(output);
        if (Path.EndsInDirectorySeparator(path) || Directory.Exists(path))
            throw new ArgumentException("로그 파일 이름을 지정하세요.");
        return path;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Su: "SuPlayer.exe --register-video" = 영상 형식을 Su플레이어에 연결 등록하고 Windows 기본 앱 화면을 연 뒤 끝냄
        if (e.Args is ["--register-video"])
        {
            try
            {
                FileAssociations.Apply(FileAssociations.Groups.First(group => group.Label == "영상").Extensions);
                FileAssociations.OpenWindowsDefaults();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "뎁스플레이어 기본 앱 등록", MessageBoxButton.OK, MessageBoxImage.Error); }
            Shutdown();
            return;
        }

        Task.Run(FileAssociations.EnsureOpenWith); // Su: 오른쪽 클릭 '연결 프로그램' 목록에 자동 등록

        FactoryEngine = CreateDefaultEngineConfig();
        Flyleaf.Controls.WPF.FlyleafAlbums.StorePath = Path.Combine(SettingsDirectory, "DepthPlayer.Albums.json"); // Su: 앨범 저장 위치
        store = new(SettingsDirectory);
        store.LoadBeforeEngine(CreateDefaultEngineConfig);
        UseTransparentWindows = Config.Startup.AllowTransparency;

        LaunchRequest launch;
        try
        {
            if (ExplorerOpen.IsActivation(e.Args))
            {
                if (ExplorerOpen.Receive(new Guid(ExplorerOpen.ClassId)) is not { } selection)
                {
                    Shutdown(1);
                    return;
                }
                launch = selection;
            }
            else
            {
                launch = LaunchRequest.Parse(e.Args, Environment.CurrentDirectory,
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            MessageBox.Show(ex.Message, "미디어 열기", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        #if DEBUG
        // Su: 디버그 빌드로도 평소처럼 쓰므로 단일 실행·트레이를 끄지 않음 (X = 트레이, 다시 실행 = 그대로 복원)
        store.Engine.FFmpegPath     = ":FFmpeg";
        store.Engine.FFmpegLogLevel = FFmpeg.LogLevel.Warning;
        store.Engine.LogLevel       = LogLevel.Debug;
        store.Engine.LogOutput      = ":debug";
        #endif

        if (Config.Startup.SingleInstance)
        {
            instance = SingleInstance.ForCurrentSession();
            if (!instance.TryAcquire())
            {
                if (instance.ForwardAsync(launch).GetAwaiter().GetResult()) { Shutdown(); return; }
                if (!instance.TryAcquire())
                {
                    MessageBox.Show("실행 중인 뎁스플레이어가 응답하지 않습니다.", "뎁스플레이어", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Shutdown(1);
                    return;
                }
            }
            instance.Listen(QueueLaunch);
        }

        // Launch inputs have already been resolved against the original working directory.
        // Resolve application-relative resources from the executable directory instead.
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        try { store.Engine.LogOutput = NormalizeEngineLogOutput(store.Engine.LogOutput); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            store.Engine.LogOutput = FactoryEngine.LogOutput;
        }

        try { Engine.Start(store.Engine); }
        catch (Exception ex)
        {
            MessageBox.Show($"뎁스플레이어 엔진을 초기화하지 못했습니다.\n\n{ex.Message}\n\n프로그램 폴더: {AppContext.BaseDirectory}",
                "뎁스플레이어 시작 실패", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        store.LoadProfiles(CreateDefaultPlayerConfig());
        initialized = true;
        FileAssociations.UpgradeOpenVerb();
        Config.Startup.PropertyChanged += StartupOptionsChanged;
        UpdateTray();
        base.OnStartup(e);
        OpenLaunch(launch);
        if (store.LoadError != null)
            MessageBox.Show(MainWindow, $"불러오지 못한 설정은 기본값으로 사용합니다.\n\n{store.LoadError}",
                "설정 불러오기 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        try
        {
            if (initialized)
            {
                Config.Startup.PropertyChanged -= StartupOptionsChanged;
                tray?.Dispose();
                #if !DEBUG
                try { store.Save(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    MessageBox.Show(ex.Message, "설정 저장 실패", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                #endif
            }
            // Engine's Exit handler changes runtime refresh settings as it disposes players.
            base.OnExit(e);
        }
        finally { instance?.Dispose(); }
    }
}
