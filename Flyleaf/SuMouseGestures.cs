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
/// 휠 위/아래 = 앞으로/뒤로 이동, 오른쪽 더블클릭 = 재생목록 열기/닫기.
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

    internal static void Attach(FlyleafME view)
    {
        var gestures = new SuMouseGestures(view);
        foreach (var window in new Window?[] { view.Host?.Surface, view.Host?.Overlay })
        {
            if (window == null) continue;
            window.PreviewMouseLeftButtonDown += gestures.LeftDown;
            window.PreviewMouseLeftButtonUp += gestures.LeftUp;
            window.PreviewMouseRightButtonUp += gestures.RightUp;
            window.MouseWheel += gestures.Wheel; // 자식 컨트롤(볼륨 등)이 처리한 휠은 오지 않음
        }
    }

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

    void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || !NoModifiers || Player is not { CanPlay: true } player) return;
        if (IsOnControl(e.OriginalSource, (Window)sender)) return;
        if (player.Renderer?.Pano360.Enabled == true) return; // 360 영상은 휠로 확대
        if (e.Delta > 0) player.SeekForward(); else player.SeekBackward();
        e.Handled = true;
    }
}
