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
            window.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(gestures.LeftUp), handledEventsToo: true);
            window.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(gestures.Move), handledEventsToo: true);
            window.LostMouseCapture += gestures.LostCapture;
            window.PreviewMouseRightButtonUp += gestures.RightUp;
            window.MouseWheel += gestures.Wheel; // 자식 컨트롤(볼륨 등)이 처리한 휠은 오지 않음
        }
        // 옆 버튼은 어느 Su플레이어 창에서 눌러도(메인 창·패널 포함) 받도록 스레드 메시지 단계에서 처리
        System.Windows.Interop.ComponentDispatcher.ThreadPreprocessMessage += gestures.SideButtons;
        return gestures;
    }

    #region 화면 끌어서 앞/뒤로 이동 (오른쪽 = 앞으로, 왼쪽 = 뒤로)
    const double DragStart = 14;              // 이만큼 가로로 끌면 이동 모드 시작
    // 화면 너비 전체를 끌면 영상 전체 길이만큼 이동 (한 번에 처음~끝까지)
    Window? dragWindow;
    double dragWidth;
    long dragOrigin, dragTarget;
    DateTime lastDragSeek;
    bool resumeAfterDrag; // 끄는 동안 일시정지했다가 놓으면 다시 재생

    /// <summary>끌어서 이동하는 중인지 (이동 중에는 재생바를 보여 줌)</summary>
    internal bool IsSeekDragging => dragWindow != null;
    internal event Action? SeekDragChanged;
    /// <summary>끄는 중 위치가 바뀔 때 (목표 시간, 전체 길이, 이동량) — 진행 막대 표시용</summary>
    internal event Action<long, long, long>? SeekDragUpdated;

    void Move(object sender, MouseEventArgs e)
    {
        if ((!leftCandidate && dragWindow == null) || e.LeftButton != MouseButtonState.Pressed ||
            Player is not { CanPlay: true, Duration: > 0 } player) return;

        var window = (Window)sender;
        var pos = window.PointToScreen(e.GetPosition(window));
        if (dragWindow == null)
        {
            if (player.Renderer?.Pano360.Enabled == true) return;
            double dx = pos.X - downPos.X, dy = pos.Y - downPos.Y;
            double width = window.PointToScreen(new Point(window.ActualWidth, 0)).X - window.PointToScreen(new Point()).X;
            double scale = width / Math.Max(1, window.ActualWidth);
            if (width <= 0 || Math.Abs(dx) < DragStart * scale || Math.Abs(dx) < Math.Abs(dy) * 1.5 || !window.CaptureMouse()) return;
            dragWindow = window;
            dragWidth = width;
            dragOrigin = dragTarget = player.CurTime;
            lastDragSeek = DateTime.MinValue;
            resumeAfterDrag = player.IsPlaying;
            if (resumeAfterDrag) player.Pause();
            leftPending = false; singleClick.Stop();
            SeekDragChanged?.Invoke();
        }
        UpdateDrag(player, pos.X - downPos.X, final: false);
        e.Handled = true;
    }

    void UpdateDrag(Player player, double dx, bool final)
    {
        long duration = player.Duration;
        long offset = (long)(dx / Math.Max(1, dragWidth) * duration);
        dragTarget = Math.Clamp(dragOrigin + offset, 0, Math.Max(0, duration - TimeSpan.FromMilliseconds(500).Ticks));

        long delta = dragTarget - dragOrigin;
        SeekDragUpdated?.Invoke(dragTarget, duration, delta);

        // 끄는 동안은 키프레임으로 미리 보고, 놓을 때는 목표 위치를 정확히 적용한다.
        // 미리 보기와 같은 위치여도 키프레임에 그대로 남을 수 있으므로 다시 요청한다.
        if (final)
            player.SeekAccurateAndPlay((int)(dragTarget / 10_000));
        else if (DateTime.UtcNow - lastDragSeek > TimeSpan.FromMilliseconds(150))
        {
            lastDragSeek = DateTime.UtcNow;
            player.Seek((int)(dragTarget / 10_000), forward: delta >= 0);
        }
    }

    internal static string Format(long ticks)
    {
        var t = TimeSpan.FromTicks(ticks);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    bool EndDrag(Window? source = null, MouseButtonEventArgs? e = null)
    {
        if (dragWindow is not { } window) return false;
        if (source != null && e != null && Player is { CanPlay: true } player)
            UpdateDrag(player, source.PointToScreen(e.GetPosition(source)).X - downPos.X, final: true);
        else if (resumeAfterDrag && Player is { CanPlay: true } resume) resume.Play();
        resumeAfterDrag = false;
        dragWindow = null;
        leftCandidate = false;
        if (window.IsMouseCaptured) window.ReleaseMouseCapture();
        SeekDragChanged?.Invoke();
        return true;
    }

    void LostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, dragWindow)) EndDrag();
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
        if (leftCandidate) downPos = window.PointToScreen(e.GetPosition(window));
    }

    void LeftUp(object sender, MouseButtonEventArgs e)
    {
        var window = (Window)sender;
        if (EndDrag(window, e)) { e.Handled = true; return; } // 끌어서 이동을 마침 (재생/일시정지 안 함)
        if (!leftCandidate) return;
        leftCandidate = false;
        var pos = window.PointToScreen(e.GetPosition(window));
        double slop = ClickSlop * VisualTreeHelper.GetDpi(window).DpiScaleX;
        if (Math.Abs(pos.X - downPos.X) > slop || Math.Abs(pos.Y - downPos.Y) > slop) return;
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

    // 마우스 옆 버튼: 뒤로가기 = 다음 영상, 앞으로가기 = 이전 영상
    // 마우스 버튼(WM_XBUTTON*)으로 오든, 드라이버가 '브라우저 뒤로/앞으로' 키(VK_BROWSER_*)로 보내든 같이 처리합니다.
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105,
              WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_XBUTTONDBLCLK = 0x020D,
              VK_BROWSER_BACK = 0xA6, VK_BROWSER_FORWARD = 0xA7, XBUTTON1 = 1, XBUTTON2 = 2;

    void SideButtons(ref System.Windows.Interop.MSG msg, ref bool handled)
    {
        bool? back = null; bool press = false;
        switch (msg.message)
        {
            case WM_XBUTTONDOWN or WM_XBUTTONDBLCLK or WM_XBUTTONUP:
                int xb = (int)(((long)msg.wParam >> 16) & 0xFFFF);
                if (xb == XBUTTON1) back = true; else if (xb == XBUTTON2) back = false;
                press = msg.message != WM_XBUTTONUP;
                break;
            case WM_KEYDOWN or WM_SYSKEYDOWN or WM_KEYUP or WM_SYSKEYUP:
                int vk = (int)(long)msg.wParam;
                if (vk == VK_BROWSER_BACK) back = true; else if (vk == VK_BROWSER_FORWARD) back = false;
                press = msg.message is WM_KEYDOWN or WM_SYSKEYDOWN && (((long)msg.lParam >> 30) & 1) == 0; // 꾹 누를 때 반복은 무시
                break;
        }
        if (back is not { } isBack) return;
        handled = true; // 떼는 메시지도 먹어서 WM_APPCOMMAND로 한 번 더 오지 않게
        if (!press) return;
        // Su플레이어 재생목록(Queue)을 따라 이동 — 재생바의 이전/다음 버튼과 같은 동작
        var queue = view.Queue;
        if (isBack) { if (queue.CanNext) queue.Next(); else if (Player?.Playlist.NextItem is { } item) Player.OpenAsync(item); }
        else        { if (queue.CanPrevious) queue.Previous(); else if (Player?.Playlist.PrevItem is { } item) Player.OpenAsync(item); }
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
