using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Flyleaf.Controls.WPF;

// Su플레이어: 재생목록 자동 숨김. 켜면 재생목록을 숨겨 두고, 마우스가 재생목록 자리(오른쪽)로 가면 보여 줍니다.
public partial class FlyleafME
{
    [StructLayout(LayoutKind.Sequential)] struct SuCursorPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out SuCursorPoint point);

    DispatcherTimer? suAutoHideTimer;
    bool suAutoHideSubscribed, suPanelRevealed = true;
    FlyleafPanel? suAutoHidePanel;
    DateTime suForceRevealUntil;

    /// <summary>
    /// Su플레이어: 재생목록을 꼭 보이게 함. 닫혀 있으면 열고, 자동 숨김 중이면 잠시(reveal 동안) 드러냄.
    /// 창이 아직 준비되지 않았으면 준비된 뒤에 다시 시도.
    /// </summary>
    public void SuShowQueuePanel(TimeSpan reveal)
    {
        if (disposed) return;
        if (!IsLoaded) { Loaded += OnLoadedShow; return; }
        void OnLoadedShow(object? s, RoutedEventArgs e) { Loaded -= OnLoadedShow; SuShowQueuePanel(reveal); }

        if (!(panels.TryGetValue("queue", out var queuePanel) && queuePanel.IsOpen))
        {
            try { ShowPanel("queue"); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { return; }
        }
        suForceRevealUntil = DateTime.UtcNow + reveal;
        UpdateSuAutoHide();
    }

    void UpdateSuAutoHide()
    {
        if (!suAutoHideSubscribed)
        {
            suAutoHideSubscribed = true;
            FlyleafPanelOverlay.Changed += (_, _) => { if (!disposed) Dispatcher.BeginInvoke(UpdateSuAutoHide); };
        }
        var panel = overlayPanel is { Definition.FillOverlayArea: false } open ? open : null;
        if (suAutoHidePanel != null && !ReferenceEquals(suAutoHidePanel, panel)) RevealSuPanel(suAutoHidePanel, true, animate: false);
        suAutoHidePanel = panel;

        if (panel == null || !FlyleafPanelOverlay.AutoHide || disposed)
        {
            suAutoHideTimer?.Stop();
            if (panel != null) RevealSuPanel(panel, true);
            return;
        }
        if (suAutoHideTimer == null)
        {
            suAutoHideTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
            suAutoHideTimer.Tick += (_, _) => SuAutoHideTick();
        }
        suAutoHideTimer.Start();
        SuAutoHideTick();
    }

    void SuAutoHideTick()
    {
        if (disposed || suAutoHidePanel is not { IsOpen: true } panel || !FlyleafPanelOverlay.AutoHide) { suAutoHideTimer?.Stop(); return; }
        // 방금 파일을 열었으면 잠시 동안은 자동 숨김이어도 보여 줌
        if (DateTime.UtcNow < suForceRevealUntil) { RevealSuPanel(panel, true); return; }
        // 검색창에 입력 중이거나 메뉴가 열려 있으면 그대로 보여 줌
        if (panel.Editor is FlyleafQueuePanel { IsSearchFocused: true } || panel.Editor.ContextMenu?.IsOpen == true) { RevealSuPanel(panel, true); return; }
        // 영상을 끌어 이동하는 중(왼쪽 버튼 누른 채)에는 숨겨진 재생목록을 새로 띄우지 않음
        if (!suPanelRevealed && System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) return;
        if (!GetCursorPos(out var cursor) || PresentationSource.FromVisual(overlayPanels) == null) return;

        Point topLeft, bottomRight;
        try
        {
            topLeft = overlayPanels.PointToScreen(new Point(0, 0));
            bottomRight = overlayPanels.PointToScreen(new Point(overlayPanels.ActualWidth, overlayPanels.ActualHeight));
        }
        catch (InvalidOperationException) { return; }

        double scale = overlayPanels.ActualWidth > 0 ? (bottomRight.X - topLeft.X) / overlayPanels.ActualWidth : 1;
        double width = (double.IsNaN(panel.Width) ? panel.ActualWidth : panel.Width) * scale;
        double margin = (suPanelRevealed ? 16 : 0) * scale; // 보이는 동안은 조금 넓게 잡아 깜빡임 방지
        bool insideVertically = cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y;
        bool inZone = panel.Side == FlyleafPanelSide.Left
            ? cursor.X >= topLeft.X && cursor.X <= topLeft.X + width + margin
            : cursor.X <= bottomRight.X && cursor.X >= bottomRight.X - width - margin;
        RevealSuPanel(panel, insideVertically && inZone);
    }

    void RevealSuPanel(FlyleafPanel panel, bool show, bool animate = true)
    {
        if (show == suPanelRevealed && panel.IsHitTestVisible == show) return;
        suPanelRevealed = show;
        panel.IsHitTestVisible = show;
        if (animate) panel.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 120 : 250)));
        else { panel.BeginAnimation(OpacityProperty, null); panel.Opacity = show ? 1 : 0; }
        // 숨겨진 동안은 재생 화면을 붙잡지 않아 커서·재생바가 평소처럼 자동으로 숨겨짐
        if (show && panel.IsOpen && panel.Mode == FlyleafPanelMode.Overlay) panel.ActivityHold ??= FlyleafPopupActivity.Hold(Player);
        else if (!show) { panel.ActivityHold?.Dispose(); panel.ActivityHold = null; }
    }

    /// <summary>재생목록이 자동 숨김으로 지금 가려져 있는지 (전체 화면 메뉴 처리용)</summary>
    public bool IsOverlayPanelAutoHidden => suAutoHidePanel != null && !suPanelRevealed;
}
