using System.Runtime.CompilerServices;

using FlyleafLib.MediaPlayer;

namespace Flyleaf.Controls.WPF;

public static class FlyleafPopupActivity
{
    sealed class State
    {
        public int Count;
        public bool WasEnabled;
    }

    sealed class HoldScope(Activity activity, State state) : IDisposable
    {
        bool disposed;

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            if (--state.Count != 0)
                return;

            activity.RefreshFullActive();
            activity.IsEnabled = state.WasEnabled;
            states.Remove(activity);
        }
    }

    sealed class EmptyScope : IDisposable
    {
        public void Dispose() { }
    }

    static readonly ConditionalWeakTable<Activity, State> states = new();

    /// <summary>메뉴·팝업이 열려 있어 활동 상태를 붙잡고 있는지 (Su플레이어 전체 화면 자동 숨김용)</summary>
    public static bool IsHeld(Player? player)
        => player != null && states.TryGetValue(player.Activity, out var state) && state.Count > 0;

    public static IDisposable Hold(Player? player)
    {
        if (player == null)
            return new EmptyScope();

        var activity = player.Activity;
        var state = states.GetValue(activity, _ => new State());
        if (state.Count++ == 0)
        {
            state.WasEnabled = activity.IsEnabled;
            activity.IsEnabled = false;
            activity.ForceFullActive();
        }

        return new HoldScope(activity, state);
    }
}
