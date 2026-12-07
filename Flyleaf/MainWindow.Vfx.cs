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

    readonly string vfxSessionDirectory = Path.Combine(Path.GetTempPath(), "DepthPlayer-VFX", Guid.NewGuid().ToString("N"));
    CancellationTokenSource? vfxTransition;
    Process? vfxProcess;
    bool vfxHostHidden, vfxResumePlayback, vfxDisposed;

    internal bool IsVfxModeActive => vfxTransition != null;

    void InitializeVfxMode() => InputManager.Current.PreProcessInput += Vfx_PreProcessInput;

    void Vfx_PreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (!IsVisible || suHiddenToTray || Keyboard.Modifiers != ModifierKeys.None ||
            e.StagingItem.Input is not KeyEventArgs { RoutedEvent: var routedEvent, Key: Key.Tab } key ||
            routedEvent != Keyboard.PreviewKeyDownEvent || !IsVfxShortcutTarget())
            return;

        // 재생 화면의 기존 Tab 처리보다 먼저 모드를 전환합니다.
        e.Cancel();
        if (!key.IsRepeat)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ToggleVfxMode));
    }

    bool IsVfxShortcutTarget()
    {
        if (!(IsActive || focusSurface?.IsActive == true || focusOverlay?.IsActive == true) ||
            MediaElement.HasFullAreaPanel)
            return false;
        var focus = Keyboard.FocusedElement as DependencyObject;
        if (focus == null) return true;
        var window = Window.GetWindow(focus);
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

    async Task RunVfxModeAsync()
    {
        using var transition = new CancellationTokenSource();
        vfxTransition = transition;
        var cancellation = transition.Token;
        int? returnPosition = null;
        string? error = null;
        try
        {
            VfxModeCheck.IsChecked = true;
            ShowVfxStatus("VFX 모드를 여는 중…", loading: true);
            var startInfo = CreateVfxProcessStartInfo();
            vfxResumePlayback = Player.IsPlaying || Player.Status == Status.Opening;
            if (Player.IsPlaying) Player.Pause();
            Directory.CreateDirectory(vfxSessionDirectory);
            string readyFile = Path.Combine(vfxSessionDirectory, "ready.json");
            string returnFile = Path.Combine(vfxSessionDirectory, "return.json");
            File.Delete(readyFile);
            File.Delete(returnFile);
            var request = new
            {
                source = GetLocalVfxSource(),
                positionSeconds = Player.CanPlay ? Math.Max(0, Player.CurTime) / (double)TimeSpan.TicksPerSecond : 0,
                ownerPid = Environment.ProcessId
            };
            await File.WriteAllTextAsync(Path.Combine(vfxSessionDirectory, "request.json"),
                JsonSerializer.Serialize(request), cancellation);
            cancellation.ThrowIfCancellationRequested();

            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("VFX process failed to start.");
            vfxProcess = process;
            await WaitForVfxStartupAsync(process, readyFile, cancellation);
            cancellation.ThrowIfCancellationRequested();

            if (Player.IsPlaying) Player.Pause();
            VfxStatusOverlay.Visibility = Visibility.Collapsed;
            vfxHostHidden = true;
            Hide();
            FocusVfxMode();
            await process.WaitForExitAsync(cancellation);
            if (process.ExitCode != 0) error = "VFX 모드가 예기치 않게 종료됐습니다.";
            else if (!vfxDisposed) returnPosition = ReadVfxReturnPosition(returnFile, request.source);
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
            if (!vfxHostHidden) StopVfxProcess(force: true);
            vfxProcess?.Dispose();
            vfxProcess = null;
            vfxTransition = null;
            bool restoreWindow = vfxHostHidden;
            vfxHostHidden = false;
            bool resumeVideo = vfxResumePlayback;
            vfxResumePlayback = false;
            if (!vfxDisposed)
            {
                VfxModeCheck.IsChecked = false;
                if (restoreWindow)
                {
                    Show();
                    Activate();
                }
                if (!suHiddenToTray && Player.CanPlay)
                {
                    if (returnPosition is int position && Math.Abs(Player.CurTime / TimeSpan.TicksPerMillisecond - position) > 1)
                    {
                        if (resumeVideo) Player.SeekAccurateAndPlay(position);
                        else Player.SeekAccurate(position);
                    }
                    else if (resumeVideo) Player.Play();
                }
                if (error != null && !suHiddenToTray)
                    ShowVfxStatus(error, loading: false);
                else
                    VfxStatusOverlay.Visibility = Visibility.Collapsed;
                if (IsVisible) MediaElement.FocusPlayback();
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
        return info;
    }

    string? GetLocalVfxSource()
    {
        string?[] sources = [Player.Playlist.Selected?.DirectUrl, MediaElement.Queue.CurrentSource?.Input, Player.Playlist.Url];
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

    int? ReadVfxReturnPosition(string file, string? openedSource)
    {
        if (openedSource == null || !Player.CanPlay || Player.IsLive ||
            !string.Equals(openedSource, GetLocalVfxSource(), StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            return null;
        try
        {
            using var response = JsonDocument.Parse(File.ReadAllText(file));
            var root = response.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                !string.Equals(Path.GetFullPath(source.GetString()!), openedSource, StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("positionSeconds", out var position) || position.ValueKind != JsonValueKind.Number ||
                !position.TryGetDouble(out var seconds) || !double.IsFinite(seconds))
                return null;
            double milliseconds = seconds * 1000;
            double duration = Player.Duration / (double)TimeSpan.TicksPerMillisecond;
            if (milliseconds < 0 || milliseconds > int.MaxValue || duration <= 0 || milliseconds > duration)
                return null;
            return (int)Math.Min(Math.Round(milliseconds), Math.Max(0, Math.Ceiling(duration) - 1));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning(ex.ToString());
            return null;
        }
    }

    async Task WaitForVfxStartupAsync(Process process, string readyFile, CancellationToken cancellation)
    {
        var elapsed = Stopwatch.StartNew();
        bool informed = false;
        while (!process.HasExited)
        {
            cancellation.ThrowIfCancellationRequested();
            if (File.Exists(readyFile)) return;
            if (elapsed.Elapsed >= VfxStartupTimeout) throw new TimeoutException("VFX startup timed out.");
            if (!informed && elapsed.Elapsed >= VfxSlowStartup)
            {
                ShowVfxStatus("VFX 화면 준비에 시간이 걸리고 있습니다. 계속 기다리거나 취소할 수 있습니다.", loading: true);
                informed = true;
            }
            await Task.Delay(100, cancellation);
        }
        throw new InvalidOperationException($"VFX process exited before startup ({process.ExitCode}).");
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

    bool FocusVfxMode()
    {
        if (!vfxHostHidden || vfxProcess == null) return false;
        try
        {
            vfxProcess.Refresh();
            nint handle = vfxProcess.MainWindowHandle;
            if (handle != 0)
            {
                const int restore = 9;
                if (IsIconic(handle)) ShowWindowAsync(handle, restore);
                SetForegroundWindow(handle);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning(ex.ToString());
        }
        return true;
    }

    void DisposeVfxMode()
    {
        vfxDisposed = true;
        InputManager.Current.PreProcessInput -= Vfx_PreProcessInput;
        StopVfxProcess(force: !vfxHostHidden);
        vfxTransition?.Cancel();
    }

    void StopVfxProcess(bool force)
    {
        if (vfxProcess == null) return;
        try
        {
            if (vfxProcess.HasExited) return;
            if (force) vfxProcess.Kill(entireProcessTree: true);
            else vfxProcess.CloseMainWindow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning(ex.ToString());
        }
    }

    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
}
