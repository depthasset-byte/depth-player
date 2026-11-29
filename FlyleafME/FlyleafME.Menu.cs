using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FlyleafLib.MediaFramework.MediaRenderer;
using FlyleafLib.MediaPlayer;
using Microsoft.Win32;
using static Flyleaf.Controls.WPF.FlyleafMenuItems;

namespace Flyleaf.Controls.WPF;

public partial class FlyleafME
{
    public event EventHandler<FlyleafMenuBuildingEventArgs>? MenuBuilding;
    public event EventHandler<FlyleafOpenInputEventArgs>? OpenInputRequested;
    /// <summary>Handles a batch selected in the Open dialog. Subscribing enables multi-select.</summary>
    public event EventHandler<IReadOnlyList<string>>? OpenFilesRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler<FlyleafPlaylistActionEventArgs>? PlaylistActionRequested;
    public static readonly DependencyProperty PlaylistStatusProperty = DependencyProperty.Register(
        nameof(PlaylistStatus), typeof(string), typeof(FlyleafME), new PropertyMetadata("재생목록"));
    public string PlaylistStatus { get => (string)GetValue(PlaylistStatusProperty); set => SetValue(PlaylistStatusProperty, value); }
    public static readonly DependencyProperty PlaylistActionsAvailableProperty = DependencyProperty.Register(
        nameof(PlaylistActionsAvailable), typeof(bool), typeof(FlyleafME), new PropertyMetadata(false));
    public bool PlaylistActionsAvailable { get => (bool)GetValue(PlaylistActionsAvailableProperty); set => SetValue(PlaylistActionsAvailableProperty, value); }
    public static readonly DependencyProperty SupportsFolderImportProperty = DependencyProperty.Register(
        nameof(SupportsFolderImport), typeof(bool), typeof(FlyleafME),
        new PropertyMetadata(false, (d, _) => ((FlyleafME)d).RefreshPanelContexts()));
    /// <summary>Shows folder import actions when the application handles AddFolder requests.</summary>
    public bool SupportsFolderImport { get => (bool)GetValue(SupportsFolderImportProperty); set => SetValue(SupportsFolderImportProperty, value); }
    internal bool HasPlaylistActionHandler => PlaylistActionRequested != null;
    internal bool CanOfferFolderImport => SupportsFolderImport && HasPlaylistActionHandler;

    internal void AddFolderMenuItem(ItemsControl menu)
    {
        if (CanOfferFolderImport)
            Add(menu, "폴더 추가…", PlaylistActionsAvailable ? () => RequestPlaylistAction(FlyleafPlaylistAction.AddFolder) : null);
    }
    bool CanChangeQueue => !disposed && (!HasPlaylistActionHandler || PlaylistActionsAvailable);
    internal void AddOpenQueueMenuItems(ItemsControl menu, bool directInput = false)
    {
        Add(menu, "파일 열기…", CanChangeQueue ? () =>
        {
            if (directInput) OpenFile();
            else if (HasPlaylistActionHandler) RequestPlaylistAction(FlyleafPlaylistAction.Open);
            else PickQueueFiles(false);
        } : null);
        if (CanOfferFolderImport)
            Add(menu, "폴더 열기…", CanChangeQueue ? () => RequestPlaylistAction(FlyleafPlaylistAction.OpenFolder) : null);
        Add(menu, "주소 열기…", CanChangeQueue ? () =>
        {
            if (directInput) OpenUrl();
            else if (HasPlaylistActionHandler) RequestPlaylistAction(FlyleafPlaylistAction.OpenUrl);
            else PromptQueueUrl(false);
        } : null);
        Add(menu, "디스크 열기…", CanOpenDisc ? () => OpenDisc(false, directInput) : null);
        Add(menu, "붙여넣기", CanChangeQueue ? () => PasteMenuInput(false, directInput) : null);
    }
    internal void AddAppendQueueMenuItems(ItemsControl menu)
    {
        Add(menu, "파일 추가…", CanChangeQueue ? () =>
        {
            if (HasPlaylistActionHandler) RequestPlaylistAction(FlyleafPlaylistAction.Add);
            else PickQueueFiles(true);
        } : null);
        AddFolderMenuItem(menu);
        Add(menu, "주소 추가…", CanChangeQueue ? () =>
        {
            if (HasPlaylistActionHandler) RequestPlaylistAction(FlyleafPlaylistAction.AddUrl);
            else PromptQueueUrl(true);
        } : null);
        Add(menu, "디스크 추가…", CanOpenDisc ? () => OpenDisc(true) : null);
        Add(menu, "붙여넣기", CanChangeQueue ? () => PasteMenuInput(true) : null);
    }
    void AddNewQueueMenuItem(ItemsControl menu)
    {
        Add(menu, "새 재생목록", CanChangeQueue ? () =>
        {
            if (HasPlaylistActionHandler) RequestPlaylistAction(FlyleafPlaylistAction.New);
            else Queue.Clear();
        } : null);
    }
    internal void AddSaveQueueMenuItems(ItemsControl menu)
    {
        if (!HasPlaylistActionHandler) return;
        Separator(menu);
        bool canSave = CanChangeQueue;
        Add(menu, "저장", canSave ? () => RequestPlaylistAction(FlyleafPlaylistAction.Save) : null);
        Add(menu, "다른 이름으로 저장…", canSave ? () => RequestPlaylistAction(FlyleafPlaylistAction.SaveAs) : null);
        Add(menu, "내보내기…", canSave ? () => RequestPlaylistAction(FlyleafPlaylistAction.Export) : null);
    }
    internal void AddQueueMenuItems(ItemsControl menu)
    {
        AddNewQueueMenuItem(menu);
        Separator(menu);
        AddOpenQueueMenuItems(menu);
        AddSaveQueueMenuItems(menu);
    }
    public void RequestPlaylistAction(FlyleafPlaylistAction action, IReadOnlyList<string>? inputs = null) => RequestPlaylistAction(new FlyleafPlaylistActionEventArgs(action, inputs));
    internal void RequestPlaylistAction(FlyleafPlaylistActionEventArgs request) => PlaylistActionRequested?.Invoke(this, request);
    ContextMenu? generalMenu;
    int menuActionGeneration;

    /// <summary>Routes a user-supplied input through application policy, then defaults to the current player.</summary>
    public void OpenInput(string input)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var request = new FlyleafOpenInputEventArgs(input);
        OpenInputRequested?.Invoke(this, request);
        if (!request.Handled) Player?.OpenAsync(input);
    }

    public void ShowContextMenu()
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        ShowContextMenu(null, PlacementMode.MousePoint);
    }

    /// <summary>Su플레이어: true면 오른쪽 클릭 메뉴를 앱이 직접 구성 (기본 메뉴 생략)</summary>
    public bool SuCompactMenu { get; set; }

    internal void ShowContextMenu(FrameworkElement? anchor, PlacementMode placement, FlyleafPlaybackBar? playbackBar = null)
    {
        if (!IsLoaded || disposed) return;
        CloseGeneralMenu();
        var menu = BuildContextMenu(); generalMenu = menu;
        menu.PlacementTarget = anchor ?? (Host.Overlay is { IsVisible: true } overlay ? overlay : Host.Surface is { IsVisible: true } surface ? surface : this);
        menu.Placement = placement;
        if (playbackBar != null) menu.Opened += (_, _) => playbackBar.TrackOpenPlaybackMenu(menu);
        menu.IsOpen = true;
    }
    void CloseGeneralMenu() { if (generalMenu != null) generalMenu.IsOpen = false; generalMenu = null; }

    ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu { Resources = Resources, MaxHeight = SystemParameters.WorkArea.Height };
        menu.SetResourceReference(StyleProperty, "FlyleafME.ThemeContextMenuStyle");
        menu.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "FlyleafME.ThemeMenuItemStyle");
        var target = Player;
        bool Current() => !disposed && target is { IsDisposed: false } && ReferenceEquals(Player, target);
        var source = target?.Playlist.Selected;
        bool CurrentInput() => Current() && ReferenceEquals(source, target!.Playlist.Selected);
        IDisposable? activity = null;
        menu.Opened += (_, _) => activity = FlyleafPopupActivity.Hold(target);
        menu.Closed += (_, _) => { activity?.Dispose(); activity = null; if (ReferenceEquals(generalMenu, menu)) generalMenu = null; };

        // Su플레이어: 간단한 메뉴만 쓰는 경우 기본 메뉴는 만들지 않고 앱이 MenuBuilding에서 채움
        if (SuCompactMenu)
        {
            MenuBuilding?.Invoke(this, new FlyleafMenuBuildingEventArgs(menu));
            return menu;
        }

        var input = Group(menu, "입력");
        AddOpenQueueMenuItems(input, directInput: true);
        Separator(input);
        Add(input, "원본 입력 복사", !string.IsNullOrEmpty(target?.Playlist.Url) ? () =>
        {
            if (CurrentInput()) { try { target!.CopyToClipboard(); } catch (Exception ex) { MenuError(ex); } }
        } : null);
        Add(input, "현재 항목 복사", !string.IsNullOrEmpty(source?.DirectUrl) ? () =>
        {
            if (CurrentInput()) { try { target!.CopyItemToClipboard(); } catch (Exception ex) { MenuError(ex); } }
        } : null);
        Separator(input);
        Add(input, "입력 닫기", Current() && (target!.CanPlay || target.Status == Status.Opening || target.Playlist.Url != null || target.Playlist.IOStream != null)
            ? () => RunMenuAction(target!, p => p.Stop()) : null);

        var queue = Group(menu, "재생목록");
        AddNewQueueMenuItem(queue);
        AddAppendQueueMenuItems(Group(queue, "추가"));
        Separator(queue);
        Add(queue, "이전 항목", Queue.CanPrevious ? () => Queue.Previous() : null);
        Add(queue, "다음 항목", Queue.CanNext ? () => Queue.Next() : null);
        Add(queue, "재생목록 검색…", CanSearchQueue ? () => { Dispatcher.BeginInvoke(new Action(ShowQueueSearch)); } : null).InputGestureText = QueueSearchShortcut ?? "";
        Separator(queue);
        if (Queue.Sources.Count >= 2)
        {
            FlyleafMenuItems.QueueSort(Group(queue, "정렬"), Queue, () => !disposed);
            Add(queue, "무작위로 섞기", () => { Queue.ShuffleItems(); ShowOSD("재생목록을 섞었습니다"); });
            Separator(queue);
        }
        Add(queue, "자동으로 다음 항목", () => Queue.AutoAdvance = !Queue.AutoAdvance, Queue.AutoAdvance).IsCheckable = true;
        Add(queue, "재생목록 반복", () => Queue.Repeat = !Queue.Repeat, Queue.Repeat).IsCheckable = true;
        PanelLink(queue, "queue");

        var playback = Group(menu, "재생");
        var speeds = Group(playback, "재생 속도");
        speeds.IsEnabled = FlyleafPlaybackActions.CanPlay(target);
        if (target != null)
        {
            FlyleafMenuItems.Speed(speeds, target, Current);
            FlyleafMenuItems.Modes(playback, target, Current);
        }
        Separator(playback);
        var chapters = Group(playback, "챕터");
        if (FlyleafPlaybackActions.CanPlay(target) && target?.Chapters is { Count: > 0 } choices)
            foreach (var chapter in choices)
                Add(chapters, $"{FlyleafPlaybackBar.FormatTime(Math.Max(0, chapter.StartTime))} · {chapter.Title}", () =>
                {
                    if (CurrentInput()) RunMenuAction(target, p => { if (p.Chapters.Contains(chapter)) p.SeekToChapter(chapter); });
                });
        else chapters.IsEnabled = false;
        var frames = Group(playback, "프레임 단위 이동");
        frames.IsEnabled = FlyleafPlaybackActions.CanStep(target);
        Add(frames, "이전 프레임", () => RunMenuAction(target!, p => { if (FlyleafPlaybackActions.CanStep(p)) p.ShowFramePrev(); }));
        Add(frames, "다음 프레임", () => RunMenuAction(target!, p => { if (FlyleafPlaybackActions.CanStep(p)) p.ShowFrameNext(); }));
        PanelLink(playback, "playback");

        var video = Group(menu, "영상");
        Add(video, "사용", Current() ? () => RunMenuAction(target!, p => p.Video.Toggle()) : null, target?.Video.Enabled == true);
        AddCaptureDeviceMenu(video, target, video: true);
        var renderer = target?.Renderer;
        bool canFrame = Current() && target!.Video.IsOpened && renderer is { Disposed: false };
        void ChangeFraming(Action<Renderer> change)
        {
            if (!CurrentInput() || !target!.Video.IsOpened || renderer is not { Disposed: false } || !ReferenceEquals(renderer, target.Renderer)) return;
            try { change(renderer); }
            catch (Exception ex) { MenuError(ex); }
        }

        if (CurrentInput() && target is { Video.IsOpened: true })
        {
            var config = target.Config.Video;
            Add(video, "초해상도(Super Resolution)", () =>
            {
                if (!CurrentInput() || !target.Video.IsOpened) return;
                try
                {
                    config.SuperResolution = !config.SuperResolution;
                    NotifySettingsEdited(target);
                }
                catch (Exception ex) { MenuError(ex); }
            }, config.SuperResolution);
        }
        Separator(video);
        var size = Group(video, "크기");
        size.IsEnabled = canFrame;
        Add(size, "창에 맞춤", canFrame ? () => ChangeFraming(r => r.SetOriginalSize(false)) : null, renderer?.OriginalSize == false);
        Add(size, "원본 크기", canFrame ? () => ChangeFraming(r => r.SetOriginalSize(true)) : null, renderer?.OriginalSize == true);
        var aspect = Group(video, "화면 비율");
        aspect.IsEnabled = canFrame && renderer?.OriginalSize == false;
        foreach (var ratio in AspectRatio.AspectRatios.Where(ratio => ratio != AspectRatio.Custom))
            Add(aspect, ratio.ToString(), canFrame ? () => ChangeFraming(r => r.AspectRatio = ratio) : null, renderer?.AspectRatio == ratio);
        Add(video, "왼쪽으로 90° 회전", canFrame ? () => ChangeFraming(r => r.RotateLeft()) : null);
        Add(video, "오른쪽으로 90° 회전", canFrame ? () => ChangeFraming(r => r.RotateRight()) : null);
        Add(video, "화면 배치 초기화", canFrame ? () => ChangeFraming(r => r.ResetViewport()) : null);
        Separator(video);
        Add(video, "스크린샷 찍기", canFrame && target!.CanPlay ? () =>
        {
            if (CurrentInput()) RunMenuAction(target, p => { if (p.Video.IsOpened) p.TakeSnapshotToFile(); });
        } : null);
        if (Current()) FlyleafTrackMenus.AddVideoTracks(video, target!, Current);
        PanelLink(video, "video");

        var audio = Group(menu, "오디오");
        Add(audio, "사용", Current() ? () => { if (Current()) RunMenuAction(target!, p => p.Audio.Toggle()); } : null, target?.Audio.Enabled == true);
        Add(audio, "음소거", Current() ? () => { if (Current()) target!.Audio.Mute = !target.Audio.Mute; } : null, target?.Audio.Mute == true);
        Separator(audio);
        AddCaptureDeviceMenu(audio, target, video: false);
        var devices = Group(audio, "출력 장치");
        if (Current())
            foreach (var endpoint in Engine.Audio.Devices)
                Add(devices, endpoint.Name, () => { if (Current()) target!.Audio.Device = endpoint; }, endpoint.Id == target!.Audio.Device?.Id);
        else devices.IsEnabled = false;
        Add(audio, "싱크 초기화", target?.Audio.IsOpened == true ? () => RunMenuAction(target, p => p.Audio.Delay = 0) : null);
        if (Current()) FlyleafTrackMenus.AddAudioTracks(audio, target!, Current);
        PanelLink(audio, "audio");

        var subtitles = Group(menu, "자막");
        Add(subtitles, "사용", Current() ? () => RunMenuAction(target!, p => p.Subtitles.Toggle()) : null, target?.Subtitles.Enabled == true);
        Add(subtitles, "싱크 초기화", target?.Subtitles.IsOpened == true ? () => RunMenuAction(target, p => p.Subtitles.Delay = 0) : null);
        if (Current()) FlyleafTrackMenus.AddSubtitleTracks(subtitles, target!, Current);
        PanelLink(subtitles, "subtitles");

        var information = Group(menu, "미디어 정보");
        Add(information, "디버그 오버레이 표시", () => Information.ShowDebugOverlay = !Information.ShowDebugOverlay, Information.ShowDebugOverlay);
        PanelLink(information, "information");
        MenuBuilding?.Invoke(this, new FlyleafMenuBuildingEventArgs(menu));
        Separator(menu);
        Add(menu, IsFullScreen ? "전체 화면 끝내기" : "전체 화면", () => SetCurrentValue(IsFullScreenProperty, !IsFullScreen));
        if (panelDefinitions.ContainsKey("settings")) Add(menu, "설정…", () => ShowPanel("settings"));
        else if (SettingsRequested != null) Add(menu, "설정…", () => SettingsRequested?.Invoke(this, EventArgs.Empty));
        return menu;
    }
    void PanelLink(ItemsControl menu, string id)
    {
        if (!panelDefinitions.ContainsKey(id)) return;
        if (menu.Items.Count > 0) Separator(menu);
        Add(menu, "패널 열기…", () => Dispatcher.BeginInvoke(new Action(() => { if (!disposed && IsLoaded && panelDefinitions.ContainsKey(id)) ShowPanel(id); })));
    }
    async void RunMenuAction(Player target, Action<Player> action)
    {
        if (disposed || target.IsDisposed || !ReferenceEquals(Player, target)) return;
        var source = target.Playlist.Selected;
        var generation = Volatile.Read(ref menuActionGeneration);
        using var activity = FlyleafPopupActivity.Hold(target);
        // Player is a WPF dependency property: validate ownership on the UI thread,
        // and use a plain generation value to cancel stale work on the worker.
        try { await Task.Run(() => { if (!target.IsDisposed && Volatile.Read(ref menuActionGeneration) == generation && ReferenceEquals(source, target.Playlist.Selected)) action(target); }); }
        catch (Exception ex) { if (!disposed && ReferenceEquals(Player, target)) MenuError(ex); }
    }
    internal bool CanOpenCaptureDevice(Player? target) => CanChangeQueue && Engine.IsLoaded && target is { IsDisposed: false } && ReferenceEquals(Player, target);
    internal void PopulateCaptureDeviceMenu(ItemsControl menu, Player? target, bool video)
    {
        FlyleafCaptureDeviceMenus.Populate(menu, video, () => CanOpenCaptureDevice(target), input =>
        {
            if (!CanOpenCaptureDevice(target)) return;
            try { OpenInput(input); }
            catch (Exception ex) { MenuError(ex); }
        });
    }
    void AddCaptureDeviceMenu(ItemsControl menu, Player? target, bool video)
    {
        var group = Group(menu, "캡처 장치");
        group.IsEnabled = CanOpenCaptureDevice(target);
        Add(group, "장치 불러오는 중…", null);
        group.SubmenuOpened += (_, e) =>
        {
            if (ReferenceEquals(e.Source, group)) PopulateCaptureDeviceMenu(group, target, video);
        };
    }
    void MenuError(Exception error) => MessageBox.Show(Window.GetWindow(this), error.Message, "미디어 작업", MessageBoxButton.OK, MessageBoxImage.Error);
    /// <summary>Shows a file picker and routes single inputs or batches through the corresponding open event.</summary>
    public void OpenFile()
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        var openFiles = OpenFilesRequested;
        var dialog = new OpenFileDialog { Title = "파일 열기", Filter = "모든 파일|*.*", Multiselect = openFiles != null };
        using var activity = FlyleafPopupActivity.Hold(Player);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || disposed) return;
        try
        {
            var files = dialog.FileNames;
            if (files.Length > 1) openFiles?.Invoke(this, files);
            else OpenInput(dialog.FileName);
        }
        catch (Exception ex) { MenuError(ex); }
    }
    void OpenUrl()
    {
        var input = PromptForInput("주소 열기", "미디어 주소");
        if (input != null) try { OpenInput(input); } catch (Exception ex) { MenuError(ex); }
    }
    /// <summary>Opens a media input or files copied to the clipboard through the normal input policy.</summary>
    public void PasteInput() => PasteMenuInput(false, directInput: true);

    void PasteMenuInput(bool append, bool directInput = false)
    {
        if (!CanChangeQueue) return;
        try
        {
            string[] inputs = Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().Cast<string>().ToArray() : [Clipboard.GetText().Trim()];
            inputs = inputs.Where(input => !string.IsNullOrWhiteSpace(input)).ToArray();
            if (inputs.Length == 0) return;
            if (directInput && inputs.Length == 1) OpenInput(inputs[0]);
            else if (directInput && OpenFilesRequested is { } openFiles) openFiles(this, inputs);
            else if (HasPlaylistActionHandler) RequestPlaylistAction(append ? FlyleafPlaylistAction.AddInputs : FlyleafPlaylistAction.OpenInputs, inputs);
            else ApplyQueueInputs(inputs, append);
        }
        catch (Exception ex) { MenuError(ex); }
    }
    void PickQueueFiles(bool append)
    {
        if (!CanChangeQueue) return;
        var dialog = new OpenFileDialog { Title = append ? "파일 추가" : "파일 열기", Filter = "모든 파일|*.*", Multiselect = true };
        using var activity = FlyleafPopupActivity.Hold(Player);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || disposed) return;
        try { ApplyQueueInputs(dialog.FileNames, append); }
        catch (Exception ex) { MenuError(ex); }
    }
    void PromptQueueUrl(bool append)
    {
        if (!CanChangeQueue) return;
        var input = PromptForInput(append ? "주소 추가" : "주소 열기", "미디어 주소", append ? "추가" : "열기");
        if (!string.IsNullOrWhiteSpace(input))
            try { ApplyQueueInputs([input], append); } catch (Exception ex) { MenuError(ex); }
    }
    void ApplyQueueInputs(IReadOnlyList<string> inputs, bool append)
    {
        if (!CanChangeQueue || inputs.Count == 0) return;
        Queue.ApplyEntries(inputs.Select(input => new FlyleafQueueEntry { Input = input }), append);
        if (!append && Queue.Sources.FirstOrDefault() is { } first)
            Queue.Open(first, play: Player?.Config.Playback.AutoPlay == true);
    }
    public string? PromptForInput(string title, string label, string acceptLabel = "열기") => PromptForText(title, label, acceptLabel, null);

    /// <summary>Su플레이어: 처음 값을 채워 둔 입력 창 (앨범 이름 바꾸기 등)</summary>
    public string? PromptForText(string title, string label, string acceptLabel, string? initialText)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        using var activity = FlyleafPopupActivity.Hold(Player);
        var dialog = new FlyleafInputDialog(title, label, acceptLabel) { Owner = Window.GetWindow(this) };
        if (!string.IsNullOrEmpty(initialText)) { dialog.Input.Text = initialText; dialog.Input.SelectAll(); }
        dialog.Resources.MergedDictionaries.Add(Resources);
        return dialog.ShowDialog() == true && !disposed ? dialog.Input.Text.Trim() : null;
    }
    bool IsGeneralMenuTarget(object original, out FlyleafPlaybackBar? playbackBar)
    {
        playbackBar = null;
        if (original is not DependencyObject source) return true;
        for (DependencyObject? item = source; item != null; item = item is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
        {
            if (item is ButtonBase or TextBoxBase or Slider or ComboBox or FlyleafPanel ||
                ReferenceEquals(item, overlayHeader) || ReferenceEquals(item, debugOverlay) ||
                item is FrameworkElement { ContextMenu: not null }) return false;
            if (item is FlyleafPlaybackBar bar) playbackBar = bar;
        }
        return true;
    }
    void HostRightClick(object sender, MouseButtonEventArgs e)
    {
        if (IsQueueSearchOpen || e.Handled || !IsGeneralMenuTarget(e.OriginalSource, out var playbackBar)) return;
        ShowContextMenu(null, PlacementMode.MousePoint, playbackBar); e.Handled = true;
    }
    void HostMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleDebugOverlayKey(sender, e, Keyboard.Modifiers)) return;
        if (IsQueueSearchOpen || e.Handled || !(e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) ||
            !IsGeneralMenuTarget(e.OriginalSource, out var playbackBar)) return;
        ShowContextMenu(e.OriginalSource as FrameworkElement, PlacementMode.Bottom, playbackBar); e.Handled = true;
    }
}
