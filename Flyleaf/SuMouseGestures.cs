using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using FlyleafLib.MediaPlayer;

using FlyleafME = Flyleaf.Controls.WPF.FlyleafME;

namespace Flyleaf;

/// <summary>
/// 팟플레이어에서 쓰던 마우스 동작을 Su플레이어 영상 영역에 붙입니다.
/// 왼쪽 클릭 = 재생/일시정지, 왼쪽 더블클릭 = 전체 화면(호스트 기본 동작),
/// 휠 위/아래 = 앞으로/뒤로 이동, 오른쪽 더블클릭 = 재생목록 열기/닫기,
/// 마우스 뒤로가기 버튼 = 다음 영상, 앞으로가기 버튼 = 이전 영상.
/// </summary>
internal sealed class SuMouseGestures
{
    const double ClickSlop = 4;

    readonly FlyleafME view;
    readonly DispatcherTimer singleClick;
    Point downPos;
    bool leftPending, leftCandidate;
    DateTime lastRightUp;
    Point lastRightPos;

    Player? Player => view.Player;

    SuMouseGestures(FlyleafME view)
    {
        this.view = view;
        singleClick = new DispatcherTimer(DispatcherPriority.Input)
        { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime) };
        singleClick.Tick += (_, _) =>
        {
            singleClick.Stop();
            if (!leftPending) return;
            leftPending = false;
            if (Player is { CanPlay: true } player) player.TogglePlayPause();
        };
    }

    internal static SuMouseGestures Attach(FlyleafME view)
    {
        var gestures = new SuMouseGestures(view);
        foreach (var window in new Window?[] { view.Host?.Surface, view.Host?.Overlay })
        {
            if (window == null) continue;
            window.PreviewMouseLeftButtonDown += gestures.LeftDown;
            window.PreviewMouseLeftButtonUp += gestures.LeftUp;
            window.PreviewMouseMove += gestures.Move;
            window.LostMouseCapture += gestures.LostCapture;
            window.PreviewMouseRightButtonUp += gestures.RightUp;
            window.PreviewMouseDown += gestures.XDown;
            window.PreviewMouseUp += gestures.XUp;
            window.MouseWheel += gestures.Wheel; // 자식 컨트롤(볼륨 등)이 처리한 휠은 오지 않음
        }
        return gestures;
    }

    #region 화면 끌어서 앞/뒤로 이동 (오른쪽 = 앞으로, 왼쪽 = 뒤로)
    const double DragStart = 14;              // 이만큼 가로로 끌면 이동 모드 시작
    // 화면 너비 전체를 끌면 영상 전체 길이만큼 이동 (한 번에 처음~끝까지)
    Window? dragWindow;
    long dragOrigin, dragTarget;
    DateTime lastDragSeek;
    bool resumeAfterDrag; // 끄는 동안 일시정지했다가 놓으면 다시 재생
    long lastSoughtTarget = -1; // 끄는 동안 마지막으로 이동한 위치

    /// <summary>끌어서 이동하는 중인지 (이동 중에는 재생바를 보여 줌)</summary>
    internal bool IsSeekDragging => dragWindow != null;
    internal event Action? SeekDragChanged;
    /// <summary>끄는 중 위치가 바뀔 때 (목표 시간, 전체 길이, 이동량) — 진행 막대 표시용</summary>
    internal event Action<long, long, long>? SeekDragUpdated;

    void Move(object sender, MouseEventArgs e)
    {
        var window = (Window)sender;
        if (dragWindow == null)
        {
            if (!leftCandidate || e.LeftButton != MouseButtonState.Pressed || Player is not { CanPlay: true, Duration: > 0 } player) return;
            var pos = e.GetPosition(window);
            double dx = pos.X - downPos.X, dy = pos.Y - downPos.Y;
            if (Math.Abs(dx) < DragStart || Math.Abs(dx) < Math.Abs(dy) * 1.5) return;
            dragWindow = window;
            dragOrigin = dragTarget = player.CurTime;
            lastSoughtTarget = -1;
            resumeAfterDrag = player.IsPlaying;
            if (resumeAfterDrag) player.Pause();
            leftPending = false; singleClick.Stop();
            window.CaptureMouse();
            SeekDragChanged?.Invoke();
        }
        if (!ReferenceEquals(window, dragWindow) || Player is not { } target) return;
        UpdateDrag(target, e.GetPosition(window).X - downPos.X, window.ActualWidth, final: false);
        e.Handled = true;
    }

    void UpdateDrag(Player player, double dx, double width, bool final)
    {
        long duration = player.Duration;
        long offset = (long)(dx / Math.Max(1, width) * duration);
        dragTarget = Math.Clamp(dragOrigin + offset, 0, Math.Max(0, duration - TimeSpan.FromMilliseconds(500).Ticks));

        long delta = dragTarget - dragOrigin;
        SeekDragUpdated?.Invoke(dragTarget, duration, delta);

        // 끄는 동안은 0.15초마다 빠르게(키프레임) 이동.
        // 놓을 때: 다시 재생할 거면 바로 시작하도록 빠른 이동(이미 그 위치면 이동 없이), 멈춘 채면 정확한 위치로
        if (final)
        {
            if (resumeAfterDrag)
            {
                if (dragTarget != lastSoughtTarget) player.Seek((int)(dragTarget / 10_000), forward: delta >= 0);
            }
            else player.SeekAccurate((int)(dragTarget / 10_000));
        }
        else if (DateTime.UtcNow - lastDragSeek > TimeSpan.FromMilliseconds(150))
        {
            lastDragSeek = DateTime.UtcNow;
            lastSoughtTarget = dragTarget;
            player.Seek((int)(dragTarget / 10_000), forward: delta >= 0);
        }
    }

    internal static string Format(long ticks)
    {
        var t = TimeSpan.FromTicks(ticks);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    bool EndDrag(MouseButtonEventArgs? e)
    {
        if (dragWindow is not { } window) return false;
        if (e != null && Player is { } player) UpdateDrag(player, e.GetPosition(window).X - downPos.X, window.ActualWidth, final: true);
        if (resumeAfterDrag && Player is { CanPlay: true } resume) resume.Play();
        resumeAfterDrag = false;
        dragWindow = null;
        leftCandidate = false;
        if (window.IsMouseCaptured) window.ReleaseMouseCapture();
        SeekDragChanged?.Invoke();
        return true;
    }

    void LostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, dragWindow)) EndDrag(null);
    }
    #endregion

    static bool NoModifiers => Keyboard.Modifiers == ModifierKeys.None;

    // 재생바·패널·버튼처럼 직접 조작하는 곳에서는 끼어들지 않습니다.
    static bool IsOnControl(object source, Window window)
    {
        for (var d = source as DependencyObject; d != null && d != window; d = Parent(d))
        {
            if (d is ButtonBase or RangeBase or TextBoxBase or Selector or ScrollBar or MenuItem or Thumb or ComboBox or Popup or ContextMenu)
                return true;
            var name = d.GetType().Name;
            if (name.Contains("PlaybackBar") || name.Contains("Panel") && d is Control || name.Contains("SeekBar") ||
                name.Contains("Volume") || name.Contains("Dialog") || name.Contains("Popup") || name.Contains("Menu"))
                return true;
        }
        return false;
    }

    static DependencyObject? Parent(DependencyObject d)
        => d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    void LeftDown(object sender, MouseButtonEventArgs e)
    {
        var window = (Window)sender;
        if (e.ClickCount >= 2)
        {   // 더블클릭: 대기 중인 한 번 클릭(재생/일시정지)을 취소하고 전체 화면은 호스트가 처리
            leftPending = false;
            singleClick.Stop();
            leftCandidate = false;
            return;
        }
        leftCandidate = NoModifiers && !IsOnControl(e.OriginalSource, window);
        downPos = e.GetPosition(window);
    }

    void LeftUp(object sender, MouseButtonEventArgs e)
    {
        if (EndDrag(e)) { e.Handled = true; return; } // 끌어서 이동을 마침 (재생/일시정지 안 함)
        if (!leftCandidate) return;
        leftCandidate = false;
        var window = (Window)sender;
        var pos = e.GetPosition(window);
        if (Math.Abs(pos.X - downPos.X) > ClickSlop || Math.Abs(pos.Y - downPos.Y) > ClickSlop) return; // 창 끌기
        leftPending = true;
        singleClick.Stop();
        singleClick.Start();
    }

    void RightUp(object sender, MouseButtonEventArgs e)
    {
        var window = (Window)sender;
        var now = DateTime.UtcNow;
        var pos = e.GetPosition(window);
        bool isDouble = (now - lastRightUp).TotalMilliseconds <= System.Windows.Forms.SystemInformation.DoubleClickTime &&
            Math.Abs(pos.X - lastRightPos.X) <= ClickSlop * 2 && Math.Abs(pos.Y - lastRightPos.Y) <= ClickSlop * 2;
        lastRightUp = now;
        lastRightPos = pos;
        if (!isDouble || !NoModifiers || IsOnControl(e.OriginalSource, window)) return;

        lastRightUp = DateTime.MinValue;
        e.Handled = true; // 두 번째 클릭으로 메뉴가 또 열리지 않게
        view.Dispatcher.BeginInvoke(() =>
        {
            foreach (Window w in Application.Current.Windows)
                if (w.IsLoaded && w.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
            view.TogglePanel("queue");
        }, DispatcherPriority.Input);
    }

    // 마우스 옆 버튼: 뒤로가기(XButton1) = 다음 영상, 앞으로가기(XButton2) = 이전 영상
    void XDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        e.Handled = true;
        if (Player is not { } player) return;
        if (e.ChangedButton == MouseButton.XButton1) player.OpenNextItem(); else player.OpenPrevItem();
    }

    void XUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2) e.Handled = true;
    }

    void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || !NoModifiers || Player is not { CanPlay: true } player) return;
        if (IsOnControl(e.OriginalSource, (Window)sender)) return;
        if (player.Renderer?.Pano360.Enabled == true) return; // 360 영상은 휠로 확대
        if (e.Delta > 0) player.SeekForward(); else player.SeekBackward();
        e.Handled = true;
    }
}
