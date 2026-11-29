using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

using Flyleaf.Controls.WPF;

namespace Flyleaf;

// Su플레이어: X로 닫으면 트레이로 숨기고, 다시 열면 보던 그대로(같은 영상·위치·창 상태) 바로 보여 줌.
// 그리고 아래 재생바의 빈 곳을 끌어도 창이 움직이게.
public partial class MainWindow
{
    bool suHiddenToTray, suResumeOnShow;
    WindowState suStateBeforeTray = WindowState.Normal;

    /// <summary>트레이로 숨김. 트레이를 쓰지 않는 설정이면 false (그때는 정말 닫음).</summary>
    bool HideToTray()
    {
        if (!App.Instance.HasTray || playlistDisposed) return false;
        if (suHiddenToTray) return true;
        suResumeOnShow = Player.IsPlaying;
        if (suResumeOnShow) Player.Pause();
        suStateBeforeTray = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        suHiddenToTray = true;
        Hide();
        return true;
    }

    /// <summary>트레이에서 다시 열 때: 창을 그대로 보여 주고, 보던 중이었으면 이어서 재생</summary>
    void RestoreFromTray()
    {
        if (!suHiddenToTray) return;
        suHiddenToTray = false;
        Show();
        WindowState = suStateBeforeTray;
        if (suResumeOnShow && Player.CanPlay) Player.Play();
        suResumeOnShow = false;
    }

    void InitializeSuBarDrag()
    {        PlaybackBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || MediaElement.IsFullScreen || WindowState != WindowState.Normal) return;
            // 버튼·탐색바·볼륨 위가 아니라 재생바의 빈 곳일 때만 창 이동
            for (var d = e.OriginalSource as DependencyObject; d != null && !ReferenceEquals(d, PlaybackBar);
                 d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ButtonBase or RangeBase or Thumb || d.GetType().Name is "FlyleafSeekBar" or "FlyleafVolumeWedge") return;
            try { DragMove(); } catch (InvalidOperationException) { }
            e.Handled = true;
        };
    }
}
