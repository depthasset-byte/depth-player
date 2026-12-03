using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Flyleaf.Controls.WPF;
using FlyleafLib;
using FlyleafLib.MediaPlayer;

internal static class PlaybackReplayChecks
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args is not [var ffmpegDirectory, var video])
            throw new ArgumentException("Usage: PlaybackReplay <FFmpeg directory> <short video>");

        var app = new Application();
        foreach (var name in new[] { "Dark", "Controls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/FlyleafME;component/Themes/{name}.xaml")
            });

        Engine.Start(new EngineConfig { FFmpegPath = ffmpegDirectory, UIRefresh = true });
        var config = new Config();
        config.Playback.AutoPlay = false;
        using var player = new Player(config);
        int completed = 0;
        player.PlaybackStopped += (_, e) =>
        {
            if (e.Success && player.Status == Status.Ended)
                Interlocked.Increment(ref completed);
        };
        var opened = player.Open(video);
        Require(opened.Success, $"Could not open test media: {opened.Error}");

        var bar = new FlyleafPlaybackBar { Player = player };
        foreach (var name in new[] { "Classic", "Modern" })
        {
            bar.Template = (ControlTemplate)app.FindResource($"FlyleafME.PlaybackBar{name}Template");
            bar.ApplyTemplate();
            PumpDispatcher(30);
            var repeat = (CheckBox)bar.Template.FindName("PART_Repeat", bar);
            var toggle = (IToggleProvider)new CheckBoxAutomationPeer(repeat);
            Require(repeat.IsEnabled && repeat.IsChecked == false, $"{name} repeat checkbox is unavailable");
            toggle.Toggle();
            PumpDispatcher(30);
            Require(player.LoopPlayback && repeat.IsChecked == true, $"{name} checkbox did not enable repeat");
            player.LoopPlayback = false;
            PumpDispatcher(30);
            Require(repeat.IsChecked == false, $"{name} checkbox did not reflect the player state");
        }

        var play = (Button)bar.Template.FindName("PART_Play", bar);
        play.Command.Execute(null);
        WaitUntil(() => Volatile.Read(ref completed) == 1, "Initial playback did not finish");
        PumpDispatcher(150);
        Require(player.Status == Status.Ended, "Unchecked repeat did not stop at the end");
        play.Command.Execute(null);
        WaitUntil(() => player.IsPlaying && player.CurTime < player.Duration / 2, "Play did not restart from the beginning");
        WaitUntil(() => Volatile.Read(ref completed) == 2, "Manual replay did not finish");
        PumpDispatcher(100);

        Require(Player.KeyDown(player, Key.Space) && Player.KeyUp(player, Key.Space), "Space did not invoke the playback shortcut");
        WaitUntil(() => player.IsPlaying && player.CurTime < player.Duration / 2, "Space did not restart from the beginning");
        WaitUntil(() => Volatile.Read(ref completed) == 3, "Space replay did not finish");
        PumpDispatcher(100);

        var repeatBox = (CheckBox)bar.Template.FindName("PART_Repeat", bar);
        var repeatToggle = (IToggleProvider)new CheckBoxAutomationPeer(repeatBox);
        repeatToggle.Toggle();
        PumpDispatcher(30);
        play.Command.Execute(null);
        WaitUntil(() => Volatile.Read(ref completed) >= 5, "Repeat did not complete a second pass with autoplay disabled");
        WaitUntil(() => player.IsPlaying, "Repeat did not begin another pass");
        repeatToggle.Toggle();
        WaitUntil(() => player.Status == Status.Ended, "Turning repeat off did not let playback stop");
        PumpDispatcher(150);
        Require(!player.LoopPlayback && !player.IsPlaying, "Playback restarted after repeat was turned off");
        Console.WriteLine("PASS: playback button and Space replay, automatic repeat, and both playback bar checkboxes.");

        void WaitUntil(Func<bool> condition, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(15))
                PumpDispatcher(25);
            Require(condition(), message);
        }
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void PumpDispatcher(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
