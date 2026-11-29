using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

using Flyleaf.Controls.WPF;

namespace Flyleaf;

// Su플레이어: 전체 화면에서는 메뉴(위 제목줄·아래 재생바)를 숨겨 두고,
// 마우스가 화면 맨 위/맨 아래 메뉴 자리로 갔을 때만 보여 줍니다.
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)] struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);

    DispatcherTimer? edgeTimer;
    bool edgeTop, edgeBottom;

    bool IsSuFullscreen => MediaElement.IsFullScreen;

    void EnsureEdgeTimer(bool fullscreen)
    {
        if (fullscreen)
        {
            if (edgeTimer == null)
            {
                edgeTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
                edgeTimer.Tick += EdgeTimer_Tick;
            }
            if (!edgeTimer.IsEnabled) { edgeTop = edgeBottom = false; edgeTimer.Start(); }
        }
        else if (edgeTimer?.IsEnabled == true)
        {
            edgeTimer.Stop();
            edgeTop = edgeBottom = false;
        }
    }

    void EdgeTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsSuFullscreen) { UpdateHeaderVisibility(); return; }
        if (!GetCursorPos(out var cursor)) return;

        var surface = MediaElement.Host?.Surface;
        var handle = surface != null ? new WindowInteropHelper(surface).Handle : IntPtr.Zero;
        var monitor = handle != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(handle).Bounds
            : System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).Bounds;
        bool onMonitor = monitor.Contains(cursor.X, cursor.Y);

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        // 메뉴가 들어갈 자리(+여유)에 마우스가 있으면 보이기. 이미 보이는 동안은 조금 더 넓게 잡아 깜빡임 방지.
        double topZone = (Math.Max(HeaderBar.ActualHeight, 24) + (edgeTop ? 12 : 2)) * dpi.DpiScaleY;
        double bottomZone = (Math.Max(PlaybackBar?.ActualHeight ?? 0, 48) + (edgeBottom ? 12 : 2)) * dpi.DpiScaleY;

        bool top = onMonitor && cursor.Y - monitor.Top <= topZone;
        bool bottom = onMonitor && monitor.Bottom - cursor.Y <= bottomZone;
        if (top == edgeTop && bottom == edgeBottom) return;

        edgeTop = top;
        edgeBottom = bottom;
        if (top || bottom) Player.Activity.RefreshFullActive(); // 커서도 다시 보이게
        UpdateHeaderVisibility();
    }

    // 재생목록 패널이 열려 있으면 패널이 활동 상태를 붙잡고 있으므로, 그때는 붙잡기를 무시하고 가장자리 위치만 봅니다.
    bool HeldByMenu => FlyleafPopupActivity.IsHeld(Player) && !MediaElement.HasOverlayPanel;

    bool SuHeaderVisibleInFullscreen()
        => edgeTop || HeaderBar.IsMouseOver || (headerVisible && HeldByMenu);

    bool SuPlaybackBarVisibleInFullscreen()
        => edgeBottom || PlaybackBar.IsMouseOver || (playbackBarVisible && HeldByMenu);

    // 화면을 끌어 이동하는 동안은 위아래 바를 숨기고 진행 막대만 보여 줌
    bool SuSeekDragging => suGestures?.IsSeekDragging == true;

    SuMouseGestures? suGestures;
}
