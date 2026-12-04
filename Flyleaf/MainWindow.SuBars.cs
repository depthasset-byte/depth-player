using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

using Flyleaf.Controls.WPF;

namespace Flyleaf;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)] struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(CursorPoint point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);

    readonly DispatcherTimer edgeTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
    bool edgeTop, edgeBottom;
    Point? openingPointer;
    SuMouseGestures? suGestures;
    bool SuSeekDragging => suGestures?.IsSeekDragging == true;

    void InitializeEdgeHover()
    {
        edgeTimer.Tick += EdgeTimer_Tick;
        IsVisibleChanged += EdgeWindowVisibilityChanged;
        ResetEdgeHover();
    }

    void DisposeEdgeHover()
    {
        edgeTimer.Stop();
        edgeTimer.Tick -= EdgeTimer_Tick;
        IsVisibleChanged -= EdgeWindowVisibilityChanged;
    }

    void EdgeWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => ResetEdgeHover();

    void ResetEdgeHover()
    {
        edgeTimer.Stop();
        edgeTop = edgeBottom = false;
        openingPointer = GetCursorPos(out var cursor) ? new Point(cursor.X, cursor.Y) : null;
        UpdateEdgeBars();
        if (IsVisible) edgeTimer.Start();
    }

    void EdgeTimer_Tick(object? sender, EventArgs e)
    {
        if (!GetCursorPos(out var cursor)) return;

        var screenPoint = new Point(cursor.X, cursor.Y);
        if (screenPoint == openingPointer) return;
        openingPointer = null;

        // 다른 창이 플레이어를 덮고 있다면 그 창 위에서는 바를 띄우지 않습니다.
        var root = GetAncestor(WindowFromPoint(cursor), 2); // GA_ROOT
        var host = MediaElement.Host;
        bool overPlayer = root != IntPtr.Zero && (root == windowSource?.Handle ||
            root == host.SurfaceHandle || root == host.OverlayHandle);
        edgeTop = overPlayer && PointerOverBar(HeaderBar, screenPoint, top: true);
        edgeBottom = overPlayer && PointerOverBar(PlaybackBar, screenPoint, top: false);

        if (edgeTop || edgeBottom) Player.Activity.RefreshFullActive();
        UpdateEdgeBars();
    }

    static bool PointerOverBar(FrameworkElement bar, Point screenPoint, bool top)
    {
        if (bar.ActualWidth <= 0 || PresentationSource.FromVisual(bar) == null) return false;
        var point = bar.PointFromScreen(screenPoint);
        double height = Math.Max(bar.ActualHeight, top ? 24 : 48);
        double y = top ? 0 : bar.ActualHeight - height;
        return new Rect(-2, y - 2, bar.ActualWidth + 4, height + 4).Contains(point);
    }

    void UpdateEdgeBars()
    {
        bool showHeader = !SuSeekDragging && (edgeTop || HeaderBar.IsMouseCaptureWithin || themePopupActivity != null);
        HeaderBar.Visibility = showHeader ? Visibility.Visible : Visibility.Hidden;

        var policy = MediaElement.UIConfig.PlaybackBar.Visibility;
        bool showPlayback = !SuSeekDragging && (policy switch
        {
            FlyleafVisibilityPolicy.Always => true,
            FlyleafVisibilityPolicy.Never => false,
            _ => edgeBottom || PlaybackBar.IsInteractionActive
        });
        var visibility = showPlayback ? Visibility.Visible : Visibility.Hidden;
        if (PlaybackBar.Visibility == visibility) return;
        if (showPlayback && policy == FlyleafVisibilityPolicy.Auto)
            PlaybackBar.ExpandDynamicControls();
        PlaybackBar.Visibility = visibility;
    }
}
