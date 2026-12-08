using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

using Flyleaf.Controls.WPF;
using FlyleafLib.MediaPlayer;

namespace Flyleaf;

public partial class MainWindow
{
    static readonly TimeSpan VfxSlowStartup = TimeSpan.FromSeconds(15);
    static readonly TimeSpan VfxStartupTimeout = TimeSpan.FromSeconds(60);
    static readonly TimeSpan VfxPollInterval = TimeSpan.FromMilliseconds(40);

    readonly string vfxSessionDirectory = Path.Combine(Path.GetTempPath(), "DepthPlayer-VFX", Guid.NewGuid().ToString("N"));
    CancellationTokenSource? vfxTransition;
    Process? vfxProcess;
    int vfxWindowPid;
    bool vfxHostHidden, vfxResumePlayback, vfxDisposed;
    bool vfxInitialized, vfxRestorePending;
    sealed record DeferredVideo(string[] Inputs, string? LocalSource, int? Position);
    DeferredVideo? vfxDeferredVideo;
    // 대기 중인 VFX 프로그램에 마지막으로 미리 열어 두게 한 파일과 위치(초).
    string? vfxStandbySource;
    double vfxStandbyPosition = -1;

    internal bool IsVfxModeActive => vfxTransition != null;
    internal bool HasPendingVfxRestore => vfxRestorePending;

    void InitializeVfxMode()
    {
        vfxInitialized = true;
        InputManager.Current.PreProcessInput += Vfx_PreProcessInput;
        Player.OpenCompleted += VfxPrewarmOpenCompleted;
        Player.PropertyChanged += VfxPrewarmPlayerChanged;
    }

    void VfxPrewarmPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 일시정지하면 그 위치를 VFX 쪽에 미리 그려 둡니다. Tab을 누르면 창만 보이면 됩니다.
        if (e.PropertyName != nameof(Player.Status) || Player.Status != Status.Paused) return;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(PrewarmVfxMode));
    }

    void VfxPrewarmOpenCompleted(object? sender, OpenCompletedArgs e)
    {
        if (e.IsSubtitles || !e.Success) return;
        // 영상이 열린 뒤 화면이 한가할 때 VFX 프로그램을 숨긴 채 미리 띄워 첫 Tab 전환을 줄입니다.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(PrewarmVfxMode));
    }

    void PrewarmVfxMode()
    {
        if (vfxDisposed || !vfxInitialized || vfxTransition != null || Player.IsPlaying) return;
        string? source = GetLocalVfxSource();
        if (source == null) return;
        double position = Player.CanPlay ? Math.Max(0, Player.CurTime) / (double)TimeSpan.TicksPerSecond : 0;
        if (vfxProcess is { HasExited: false } &&
            string.Equals(source, vfxStandbySource, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(position - vfxStandbyPosition) < 0.001)
            return;
        try
        {
            // 대기 중인 VFX 프로그램이 현재 파일·위치를 숨긴 채 열고 그려 둡니다(standby 요청).
            Directory.CreateDirectory(vfxSessionDirectory);
            SettingsFile.Write(Path.Combine(vfxSessionDirectory, "request.json"), JsonSerializer.Serialize(new
            {
                requestId = "standby-" + Guid.NewGuid().ToString("N"), standby = true, source, positionSeconds = position,
                ownerPid = Environment.ProcessId, activateOnShow = false
            }));
            vfxStandbySource = source;
            vfxStandbyPosition = position;
            GetOrStartVfxProcess();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            // 미리 띄우기는 선택 기능입니다. 실패하면 Tab을 누를 때 기존처럼 새로 시작합니다.
            Trace.TraceWarning(ex.ToString());
        }
    }

    internal void RequestVfxRestore()
    {
        vfxRestorePending = true;
        ScheduleVfxRestore();
    }

    internal void OpenVfxDirect(string[] inputs)
    {
        if (vfxTransition != null || vfxDisposed) return;
        RestoreFromTray(showVideo: false);
        vfxRestorePending = false;
        if (inputs.Length > 0)
        {
            var media = inputs.Where(input => !IsPlaylistInput(input) &&
                !FlyleafLib.Utils.ExtensionsSubtitles.Contains(FlyleafLib.Utils.GetUrlExtention(input)));
            vfxDeferredVideo = new(inputs, FindLocalVfxSource(media), null);
        }
        else if (!vfxInitialized && vfxDeferredVideo == null &&
                 LoadResume() is { } resume && FindLocalVfxSource([resume.Input]) is { } savedSource && File.Exists(savedSource))
        {
            bool nearEnd = resume.Duration > 0 && resume.Duration - resume.Position < TimeSpan.FromSeconds(15).Ticks;
            int position = nearEnd ? 0 : (int)Math.Clamp(resume.Position / TimeSpan.TicksPerMillisecond, 0, int.MaxValue);
            vfxDeferredVideo = new([resume.Input], savedSource, position);
        }
        if (vfxDeferredVideo != null) suLaunchInput = true;
        App.Instance.ActivatePlayerWindow(this);
        _ = RunVfxModeAsync(startHidden: !IsVisible);
    }

    void ScheduleVfxRestore()
    {
        if (!vfxRestorePending || vfxDisposed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (!vfxRestorePending || !vfxInitialized || vfxDisposed ||
                !IsVisible || suHiddenToTray || WindowState == WindowState.Minimized ||
                playlistOperation || MediaElement.Queue.IsOpening || Player.Status == Status.Opening ||
                vfxTransition != null)
                return;
            ToggleVfxMode();
        }));
    }

    void Vfx_PreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (!IsVisible || suHiddenToTray || Keyboard.Modifiers != ModifierKeys.None ||
            e.StagingItem.Input is not KeyEventArgs { RoutedEvent: var routedEvent, Key: Key.Tab } key ||
            routedEvent != Keyboard.PreviewKeyDownEvent || !IsVfxShortcutTarget(key))
            return;

        // 재생 화면의 기존 Tab 처리보다 먼저 모드를 전환합니다.
        e.Cancel();
        if (!key.IsRepeat)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ToggleVfxMode));
    }

    bool IsVfxShortcutTarget(KeyEventArgs key)
    {
        if (!(IsActive || focusSurface?.IsActive == true || focusOverlay?.IsActive == true || IsPlaybackForeground()) ||
            MediaElement.HasFullAreaPanel)
            return false;
        var focus = key.OriginalSource as DependencyObject ?? Keyboard.FocusedElement as DependencyObject;
        if (focus == null) return true;
        var window = focus as Window ?? Window.GetWindow(focus);
        if (window == null ||
            (!ReferenceEquals(window, this) && !ReferenceEquals(window, focusSurface) && !ReferenceEquals(window, focusOverlay)))
            return false;
        for (var item = focus; item != null; item = item is Visual or Visual3D
                 ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
            if (item is TextBoxBase or PasswordBox or ComboBox or MenuBase or FlyleafPanel or FlyleafQuickQueueSearch)
                return false;
        return true;
    }

    void VfxModeCheck_Click(object sender, RoutedEventArgs e) => ToggleVfxMode();

    async void ToggleVfxMode()
    {
        if (!IsVisible || suHiddenToTray || vfxDisposed) return;
        if (vfxTransition != null)
        {
            CancelVfxStartup();
            return;
        }
        vfxRestorePending = false;
        await RunVfxModeAsync();
    }

    void VfxStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (vfxTransition != null)
            CancelVfxStartup();
        else
        {
            VfxStatusOverlay.Visibility = Visibility.Collapsed;
            MediaElement.FocusPlayback();
        }
    }

    async Task RunVfxModeAsync(bool startHidden = false)
    {
        using var transition = new CancellationTokenSource();
        vfxTransition = transition;
        var cancellation = transition.Token;
        bool keepResident = false;
        bool closeRequested = false;
        bool restoreForeground = false;
        int? returnPosition = null;
        string? error = null;
        try
        {
            VfxModeCheck.IsChecked = true;
            ShowVfxStatus("VFX 모드를 여는 중…", loading: true);
            vfxResumePlayback = suResumeOnShow || Player.IsPlaying || Player.Status == Status.Opening;
            suResumeOnShow = false;
            if (Player.IsPlaying) Player.Pause();
            Directory.CreateDirectory(vfxSessionDirectory);
            string readyFile = Path.Combine(vfxSessionDirectory, "ready.json");
            string returnFile = Path.Combine(vfxSessionDirectory, "return.json");
            File.Delete(readyFile);
            File.Delete(returnFile);
            string? source = vfxDeferredVideo is { } deferred ? deferred.LocalSource : GetLocalVfxSource();
            double positionSeconds = vfxDeferredVideo is { } startup
                ? (startup.Position ?? 0) / 1000.0
                : Player.CanPlay ? Math.Max(0, Player.CurTime) / (double)TimeSpan.TicksPerSecond : 0;
            var startupTime = Stopwatch.StartNew();
            string requestId = await WriteVfxRequestAsync(source, positionSeconds, startHidden, cancellation);
            bool reused = vfxProcess is { HasExited: false };
            var process = GetOrStartVfxProcess();
            int? readyPid = await WaitForVfxStartupAsync(process, readyFile, requestId, startupTime, cancellation);
            if (readyPid == null && reused)
            {
                // 상주 창의 대기 종료가 재진입과 겹친 경우 새 프로세스로 한 번 다시 요청합니다.
                requestId = await WriteVfxRequestAsync(source, positionSeconds, startHidden, cancellation);
                process = GetOrStartVfxProcess();
                readyPid = await WaitForVfxStartupAsync(process, readyFile, requestId, startupTime, cancellation);
            }
            if (readyPid == null)
                throw new InvalidOperationException($"VFX process exited before startup ({process.ExitCode}).");
            cancellation.ThrowIfCancellationRequested();

            if (Player.IsPlaying) Player.Pause();
            VfxStatusOverlay.Visibility = Visibility.Collapsed;
            vfxHostHidden = true;
            vfxWindowPid = readyPid.Value;
            // 현재 영상 창에 있는 foreground 권한을 숨기기 전에 VFX 창으로 넘깁니다.
            if (IsPlaybackForeground()) FocusVfxMode();
            if (IsVisible) Hide();
            App.Instance.RememberVfxMode(true);
            using var result = await WaitForVfxReturnAsync(process, returnFile, requestId, cancellation);
            if (result == null)
                error = "VFX 모드가 예기치 않게 종료됐습니다.";
            else
            {
                var reply = result.RootElement;
                string? action = reply.TryGetProperty("action", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;
                if (action is "video" or "close")
                {
                    keepResident = true;
                    closeRequested = action == "close";
                    restoreForeground = !closeRequested &&
                        reply.TryGetProperty("restoreForeground", out var foreground) && foreground.ValueKind == JsonValueKind.True;
                    returnPosition = ReadVfxReturnPosition(reply, source);
                }
                else
                    error = "VFX 모드의 종료 상태를 확인할 수 없습니다.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (FileNotFoundException ex)
        {
            Trace.TraceError(ex.ToString());
            error = "VFX 모드 실행 파일을 찾을 수 없습니다. 뎁스플레이어를 업데이트한 뒤 다시 시도해 주세요.";
        }
        catch (TimeoutException ex)
        {
            Trace.TraceError(ex.ToString());
            error = "60초 안에 VFX 화면이 열리지 않았습니다. 파일이나 네트워크 연결을 확인한 뒤 다시 시도해 주세요.";
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            error = "VFX 모드를 열 수 없습니다. 뎁스플레이어 설치 상태를 확인한 뒤 다시 시도해 주세요.";
        }
        finally
        {
            if (!keepResident) await StopVfxProcessAsync();
            vfxTransition = null;
            bool restoreWindow = startHidden || vfxHostHidden;
            vfxHostHidden = false;
            vfxWindowPid = 0;
            try
            {
                if (!vfxDisposed) await CompleteVfxTransitionAsync(restoreWindow, keepResident, closeRequested,
                    restoreForeground, returnPosition, error);
            }
            finally { vfxResumePlayback = false; }
        }
    }

    async Task CompleteVfxTransitionAsync(bool restoreWindow, bool returned, bool closeRequested, bool restoreForeground,
        int? returnPosition, string? error)
    {
        VfxModeCheck.IsChecked = false;
        VfxStatusOverlay.Visibility = Visibility.Collapsed;
        if (vfxDeferredVideo is { } deferred && returnPosition is int deferredPosition)
            vfxDeferredVideo = deferred with { Position = deferredPosition };
        bool seek = vfxDeferredVideo == null && Player.CanPlay && returnPosition is int position &&
            Math.Abs(Player.CurTime / TimeSpan.TicksPerMillisecond - position) > 1;
        if (closeRequested)
        {
            App.Instance.RememberVfxMode(true);
            if (seek) Player.SeekAccurate(returnPosition!.Value);
            vfxRestorePending = true;
            Close();
            if (suHiddenToTray || vfxDisposed) return;
            vfxRestorePending = false;
        }
        if (restoreWindow)
        {
            // Qt가 사용자 입력으로 전환한 경우에만 foreground 활성화를 요청합니다.
            bool activateOnShow = ShowActivated;
            ShowActivated = false;
            try { Show(); }
            finally { ShowActivated = activateOnShow; }
            if (restoreForeground)
            {
                Activate();
                MediaElement.FocusPlayback(restoreModeFocus: true);
            }
        }
        if (returned && !closeRequested) App.Instance.RememberVfxMode(false);
        if (error != null && !suHiddenToTray) ShowVfxStatus(error, loading: false);
        if (vfxDeferredVideo is { } pending)
        {
            vfxDeferredVideo = null;
            if (pending.LocalSource is { } input && pending.Position is > 0)
                PrepareResume(new ResumeState { Input = input, Position = (long)pending.Position.Value * TimeSpan.TicksPerMillisecond });
            await OpenLaunchInputsAsync(pending.Inputs);
        }
        else if (!suHiddenToTray && Player.CanPlay)
        {
            if (seek && !closeRequested)
            {
                if (vfxResumePlayback) Player.SeekAccurateAndPlay(returnPosition!.Value);
                else Player.SeekAccurate(returnPosition!.Value);
            }
            else if (vfxResumePlayback) Player.Play();
        }
        if (IsVisible) MediaElement.FocusPlayback(restoreModeFocus: restoreForeground);
    }

    Process GetOrStartVfxProcess()
    {
        if (vfxProcess is { HasExited: false }) return vfxProcess;
        vfxProcess?.Dispose();
        vfxProcess = null;
        File.Delete(Path.Combine(vfxSessionDirectory, "shutdown.json"));
        return vfxProcess = Process.Start(CreateVfxProcessStartInfo())
            ?? throw new InvalidOperationException("VFX process failed to start.");
    }

    async Task<string> WriteVfxRequestAsync(string? source, double positionSeconds, bool activateOnShow, CancellationToken cancellation)
    {
        string requestId = Guid.NewGuid().ToString("N");
        string file = Path.Combine(vfxSessionDirectory, "request.json");
        string json = JsonSerializer.Serialize(new { requestId, source, positionSeconds, ownerPid = Environment.ProcessId, activateOnShow });
        for (int attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                SettingsFile.Write(file, json);
                return requestId;
            }
            catch (IOException) when (attempt < 2)
            {
                await Task.Delay(VfxPollInterval, cancellation);
            }
        }
    }

    ProcessStartInfo CreateVfxProcessStartInfo()
    {
        string runtime = Path.Combine(AppContext.BaseDirectory, "Vfx");
        string executable = Path.Combine(runtime, "DepthPlayerVfx.exe");
        string? script = null;
        string? devPython = Environment.GetEnvironmentVariable("DEPTHPLAYER_VFX_PYTHON");
        string? devSource = Environment.GetEnvironmentVariable("DEPTHPLAYER_VFX_SOURCE");
        if (!string.IsNullOrWhiteSpace(devPython) && !string.IsNullOrWhiteSpace(devSource))
        {
            runtime = Path.GetFullPath(devSource);
            executable = devPython;
            script = Path.Combine(runtime, "main.py");
            if (!File.Exists(script)) throw new FileNotFoundException("VFX entry point not found.", script);
        }
        if (!File.Exists(executable)) throw new FileNotFoundException("VFX executable not found.", executable);
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = runtime,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (script != null) info.ArgumentList.Add(script);
        info.ArgumentList.Add("--host-session");
        info.ArgumentList.Add(vfxSessionDirectory);
        info.ArgumentList.Add("--resident");
        return info;
    }

    string? GetLocalVfxSource() =>
        FindLocalVfxSource([Player.Playlist.Selected?.DirectUrl, MediaElement.Queue.CurrentSource?.Input, Player.Playlist.Url]);

    static string? FindLocalVfxSource(IEnumerable<string?> sources)
    {
        foreach (string? source in sources)
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            string candidate = source;
            if (source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile)
                candidate = uri.LocalPath;
            if (Path.IsPathFullyQualified(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    int? ReadVfxReturnPosition(JsonElement root, string? openedSource)
    {
        if (openedSource == null || (vfxDeferredVideo == null &&
            (!Player.CanPlay || Player.IsLive || !string.Equals(openedSource, GetLocalVfxSource(), StringComparison.OrdinalIgnoreCase))))
            return null;
        try
        {
            if (!root.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                !string.Equals(Path.GetFullPath(source.GetString()!), openedSource, StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("positionSeconds", out var position) || position.ValueKind != JsonValueKind.Number ||
                !position.TryGetDouble(out var seconds) || !double.IsFinite(seconds))
                return null;
            double milliseconds = seconds * 1000;
            if (milliseconds < 0 || milliseconds > int.MaxValue) return null;
            if (vfxDeferredVideo != null) return (int)Math.Round(milliseconds);
            double duration = Player.Duration / (double)TimeSpan.TicksPerMillisecond;
            if (duration <= 0 || milliseconds > duration)
                return null;
            return (int)Math.Min(Math.Round(milliseconds), Math.Max(0, Math.Ceiling(duration) - 1));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning(ex.ToString());
            return null;
        }
    }

    static JsonDocument? ReadVfxMessage(string file, string requestId)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var message = JsonDocument.Parse(stream);
            if (message.RootElement.ValueKind == JsonValueKind.Object &&
                message.RootElement.TryGetProperty("requestId", out var id) &&
                id.ValueKind == JsonValueKind.String && id.ValueEquals(requestId))
                return message;
            message.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning(ex.ToString());
        }
        return null;
    }

    async Task<int?> WaitForVfxStartupAsync(Process process, string readyFile, string requestId,
        Stopwatch elapsed, CancellationToken cancellation)
    {
        bool informed = false;
        while (!process.HasExited)
        {
            cancellation.ThrowIfCancellationRequested();
            using var ready = ReadVfxMessage(readyFile, requestId);
            if (ready != null)
            {
                var message = ready.RootElement;
                return message.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number &&
                    pid.TryGetInt32(out int value) && value > 0 ? value : process.Id;
            }
            if (elapsed.Elapsed >= VfxStartupTimeout) throw new TimeoutException("VFX startup timed out.");
            if (!informed && elapsed.Elapsed >= VfxSlowStartup)
            {
                ShowVfxStatus("VFX 화면 준비에 시간이 걸리고 있습니다. 계속 기다리거나 취소할 수 있습니다.", loading: true);
                informed = true;
            }
            await Task.Delay(VfxPollInterval, cancellation);
        }
        return null;
    }

    static async Task<JsonDocument?> WaitForVfxReturnAsync(Process process, string file, string requestId, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = ReadVfxMessage(file, requestId);
            if (result != null) return result;
            if (process.HasExited) return ReadVfxMessage(file, requestId);
            await Task.Delay(VfxPollInterval, cancellation);
        }
    }

    void ShowVfxStatus(string message, bool loading)
    {
        VfxStatusText.Text = message;
        VfxStatusProgress.IsIndeterminate = loading;
        VfxStatusProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        VfxStatusButton.Content = loading ? "취소" : "닫기";
        VfxStatusOverlay.Visibility = Visibility.Visible;
    }

    void PauseVideoInVfxMode()
    {
        if (vfxTransition == null || !Player.IsPlaying) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (vfxTransition is { IsCancellationRequested: false } && !vfxDisposed && Player.IsPlaying)
                Player.Pause();
        }));
    }

    void CancelVfxStartup()
    {
        if (!vfxHostHidden) vfxTransition?.Cancel();
    }

    bool IsPlaybackForeground()
    {
        nint foreground = GetForegroundWindow();
        return foreground != 0 && (foreground == windowSource?.Handle ||
            foreground == MediaElement.Host.SurfaceHandle || foreground == MediaElement.Host.OverlayHandle);
    }

    bool FocusVfxMode()
    {
        if (!vfxHostHidden || vfxProcess == null) return false;
        try
        {
            using var windowProcess = vfxWindowPid != 0 && vfxWindowPid != vfxProcess.Id
                ? Process.GetProcessById(vfxWindowPid) : null;
            var process = windowProcess ?? vfxProcess;
            process.Refresh();
            nint handle = process.MainWindowHandle;
            if (handle != 0)
            {
                const int restore = 9;
                if (IsIconic(handle)) ShowWindowAsync(handle, restore);
                SetForegroundWindow(handle);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning(ex.ToString());
        }
        return true;
    }

    void DisposeVfxMode()
    {
        vfxDisposed = true;
        InputManager.Current.PreProcessInput -= Vfx_PreProcessInput;
        Player.OpenCompleted -= VfxPrewarmOpenCompleted;
        Player.PropertyChanged -= VfxPrewarmPlayerChanged;
        vfxTransition?.Cancel();
        _ = StopVfxProcessAsync();
    }

    async Task StopVfxProcessAsync()
    {
        using var process = vfxProcess;
        vfxProcess = null;
        if (process == null) return;
        try
        {
            if (process.HasExited) return;
            try
            {
                SettingsFile.Write(Path.Combine(vfxSessionDirectory, "shutdown.json"),
                    JsonSerializer.Serialize(new { ownerPid = Environment.ProcessId }));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(ex.ToString());
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning(ex.ToString());
        }
    }

    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
}
