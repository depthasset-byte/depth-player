using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using DiscType = Flyleaf.Controls.WPF.FlyleafDiscInput.DiscType;

namespace Flyleaf.Controls.WPF;

/// <summary>Opens a disc title through FFmpeg's existing protocol/demuxer, without disc navigation.</summary>
internal sealed class FlyleafDiscDialog : FlyleafModalDialog
{
    readonly bool blurayAvailable, dvdAvailable;
    readonly ComboBox type = new(), drives = new(), minimumDuration = new();
    readonly ListBox playlists = new() { SelectionMode = SelectionMode.Extended, MaxHeight = 180, DisplayMemberPath = nameof(FlyleafMplsReader.Playlist.Label) };
    readonly TextBox playlist = new();
    readonly TextBlock playlistStatus = FlyleafPanelUI.Text("", secondary: true);
    FlyleafMplsReader.Playlist[] availablePlaylists = [];
    CancellationTokenSource? playlistScan;
    readonly TextBox location = new(), title = new() { Text = "1" }, angle = new() { Text = "1" }, chapter = new() { Text = "1" };
    readonly TextBlock detection = FlyleafPanelUI.Text("", secondary: true), error = FlyleafPanelUI.ValidationMessage();
    readonly StackPanel playlistRow = new(), titleRow = new();
    string? inspectedLocation;
    DiscType detectedType;
    string? discRoot;
    internal string[] Inputs { get; private set; } = [];

    // The playlist scan is advisory; manual or automatic selection remains available.

    internal FlyleafDiscDialog(bool append, ResourceDictionary theme) : base(append ? "디스크 추가" : "디스크 열기")
    {
        Resources.MergedDictionaries.Add(theme);
        (blurayAvailable, dvdAvailable) = FlyleafDiscInput.Capabilities();
        var body = new StackPanel { Width = 480, Margin = new Thickness(18) };
        AddField(body, "디스크 종류", type);
        type.Items.Add(new ComboBoxItem { Content = "자동", IsEnabled = blurayAvailable || dvdAvailable });
        type.Items.Add(new ComboBoxItem { Content = blurayAvailable ? "Blu-ray" : "Blu-ray (이 FFmpeg 빌드에서 지원 안 함)", IsEnabled = blurayAvailable });
        type.Items.Add(new ComboBoxItem { Content = dvdAvailable ? "DVD" : "DVD (이 FFmpeg 빌드에서 지원 안 함)", IsEnabled = dvdAvailable });
        type.SelectedIndex = 0;

        AddField(body, "광학 드라이브", drives);
        drives.Items.Add("드라이브 선택…");
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.CDRom) drives.Items.Add(drive.Name);
        drives.SelectedIndex = 0;

        AddField(body, "디스크 위치", location);
        var browse = FlyleafPanelUI.Button("폴더 찾아보기…");
        var iso = FlyleafPanelUI.Button("DVD ISO 찾아보기…");
        iso.IsEnabled = dvdAvailable; iso.Margin = new Thickness(8, 0, 0, 0);
        var locations = new StackPanel { Orientation = Orientation.Horizontal };
        locations.Children.Add(browse); locations.Children.Add(iso); body.Children.Add(locations);
        body.Children.Add(detection);
        body.Children.Add(FlyleafPanelUI.SectionHeading("고급 옵션", topMargin: 16));
        playlistRow.Children.Add(FlyleafPanelUI.Text("Blu-ray 재생목록 · 하나 이상 선택 (Ctrl/Shift)"));
        var playlistActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        minimumDuration.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        foreach (var label in new[] { "모든 길이", "5분 이상", "20분 이상", "60분 이상" }) minimumDuration.Items.Add(label);
        minimumDuration.SelectedIndex = 0;
        AutomationProperties.SetName(minimumDuration, "최소 재생목록 길이");
        var selectAll = FlyleafPanelUI.Button("표시된 항목 모두 선택"); selectAll.Margin = new Thickness(8, 0, 0, 0);
        var clear = FlyleafPanelUI.Button("선택 해제"); clear.Margin = new Thickness(8, 0, 0, 0);
        playlistActions.Children.Add(minimumDuration); playlistActions.Children.Add(selectAll); playlistActions.Children.Add(clear);
        playlistRow.Children.Add(playlistActions);
        playlists.SetResourceReference(Control.BackgroundProperty, "FlyleafME.RaisedSurfaceBrush");
        playlists.SetResourceReference(Control.ForegroundProperty, "FlyleafME.TextBrush");
        playlists.SetResourceReference(Control.BorderBrushProperty, "FlyleafME.BorderBrush");
        playlists.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "FlyleafME.SuggestionItemStyle");
        AutomationProperties.SetName(playlists, "Blu-ray 재생목록");
        playlistRow.Children.Add(playlists); playlistRow.Children.Add(playlistStatus);
        AddField(playlistRow, "재생목록 번호 직접 입력 (비우면 선택이 없을 때 자동)", playlist);
        minimumDuration.SelectionChanged += (_, _) => { if (playlistScan == null) FilterPlaylists(); };
        selectAll.Click += (_, _) => playlists.SelectAll();
        clear.Click += (_, _) => { playlists.UnselectAll(); playlist.Clear(); };
        playlists.SelectionChanged += (_, _) => { if (playlists.SelectedItems.Count > 0) playlist.Clear(); };
        playlist.TextChanged += (_, _) => { if (playlist.Text.Length > 0) playlists.UnselectAll(); };
        AddField(titleRow, "DVD 타이틀", title);
        body.Children.Add(playlistRow); body.Children.Add(titleRow);
        AddField(body, "앵글 (1 = 첫 번째)", angle);
        AddField(body, "시작 챕터", chapter);
        body.Children.Add(FlyleafPanelUI.Text("타이틀 직접 재생만 지원합니다. Blu-ray ISO 이미지는 먼저 Windows에서 마운트하세요. 디스크 메뉴는 지원하지 않습니다.", secondary: true));
        body.Children.Add(error);

        var accept = FlyleafPanelUI.Button(append ? "추가" : "열기"); accept.IsDefault = true;
        accept.IsEnabled = blurayAvailable || dvdAvailable;
        var cancel = FlyleafPanelUI.Button("취소"); cancel.IsCancel = true; cancel.Margin = new Thickness(8, 0, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(accept); actions.Children.Add(cancel); body.Children.Add(actions);
        Body.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 100) };

        drives.SelectionChanged += (_, _) =>
        {
            if (drives.SelectedIndex > 0 && drives.SelectedItem is string path) SetLocation(path);
        };
        location.LostKeyboardFocus += (_, _) => InspectLocation();
        type.SelectionChanged += (_, _) => UpdateType();
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "디스크 루트, BDMV 또는 VIDEO_TS 폴더 선택" };
            if (dialog.ShowDialog(this) == true) SetLocation(dialog.FolderName);
        };
        iso.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "DVD 이미지 선택", Filter = "디스크 이미지 (*.iso)|*.iso", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) { type.SelectedIndex = (int)DiscType.Dvd; SetLocation(dialog.FileName); }
        };
        accept.Click += (_, _) => Accept();
        if (drives.Items.Count == 2) drives.SelectedIndex = 1;
        else UpdateType();
        Loaded += (_, _) => location.Focus();
        Closed += (_, _) => playlistScan?.Cancel();
    }

    static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(FlyleafPanelUI.Text(label));
        control.SetResourceReference(StyleProperty, control is ComboBox ? "FlyleafME.ComboBoxStyle" : "FlyleafME.InputStyle");
        control.Margin = new Thickness(0, 4, 0, 8);
        AutomationProperties.SetName(control, label);
        panel.Children.Add(control);
    }

    DiscType SelectedType => type.SelectedIndex < 0 ? DiscType.Auto : (DiscType)type.SelectedIndex;
    DiscType EffectiveType => SelectedType == DiscType.Auto ? detectedType : SelectedType;

    void SetLocation(string path)
    {
        location.Text = path;
        InspectLocation();
    }

    void InspectLocation()
    {
        string path = location.Text.Trim();
        if (path == inspectedLocation) return;
        inspectedLocation = path; discRoot = null; detectedType = DiscType.Auto;
        playlistScan?.Cancel(); playlistScan = null;
        availablePlaylists = []; playlists.ItemsSource = null; playlist.Clear(); playlistStatus.Text = "";
        minimumDuration.SelectedIndex = 0;
        error.Text = "";
        try
        {
            if (path.Length > 0)
            {
                // A drive letter alone refers to its root, not the drive's current working directory.
                if (path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') path += Path.DirectorySeparatorChar;
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Directory.Exists(path))
                {
                    discRoot = FlyleafDiscInput.NormalizeRoot(path);
                    var (bd, dvd) = FlyleafDiscInput.Structures(discRoot);
                    detectedType = bd == dvd ? DiscType.Auto : bd ? DiscType.Bluray : DiscType.Dvd;
                    if (bd) LoadPlaylists(discRoot);
                }
                else if (File.Exists(path) && Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase)) discRoot = path;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error.Text = ex.Message;
        }
        UpdateType();
    }

    async void LoadPlaylists(string root)
    {
        var scan = new CancellationTokenSource(); playlistScan = scan;
        playlistStatus.Text = "재생목록 정보 읽는 중…";
        try
        {
            var found = await Task.Run(() => FlyleafMplsReader.Scan(root, scan.Token), scan.Token);
            if (scan.IsCancellationRequested || !ReferenceEquals(playlistScan, scan)) return;
            availablePlaylists = found;
            FilterPlaylists();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!scan.IsCancellationRequested && ReferenceEquals(playlistScan, scan)) playlistStatus.Text = "재생목록 정보를 읽을 수 없음: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(playlistScan, scan)) playlistScan = null;
            scan.Dispose();
        }
    }

    void FilterPlaylists()
    {
        int minutes = minimumDuration.SelectedIndex switch { 1 => 5, 2 => 20, 3 => 60, _ => 0 };
        var selected = playlists.SelectedItems.Cast<FlyleafMplsReader.Playlist>().Select(item => item.Number).ToHashSet();
        var visible = availablePlaylists.Where(item => minutes == 0 || item.Duration is { } duration && duration.TotalMinutes >= minutes).ToArray();
        playlists.ItemsSource = visible;
        foreach (var item in visible) if (selected.Contains(item.Number)) playlists.SelectedItems.Add(item);
        playlistStatus.Text = availablePlaylists.Length == 0 ? "재생목록이 없습니다. 자동 또는 직접 입력으로 선택할 수 있습니다." : $"재생목록 {availablePlaylists.Length}개 중 {visible.Length}개 · 긴 순서";
    }

    void UpdateType()
    {
        var effective = EffectiveType;
        playlistRow.Visibility = effective != DiscType.Dvd ? Visibility.Visible : Visibility.Collapsed;
        titleRow.Visibility = effective == DiscType.Dvd ? Visibility.Visible : Visibility.Collapsed;
        detection.Text = detectedType switch
        {
            DiscType.Bluray => "Blu-ray 구조 감지됨",
            DiscType.Dvd => "DVD 구조 감지됨",
            _ => discRoot != null && File.Exists(discRoot) ? "DVD ISO: 종류를 DVD로 직접 선택하세요" : "마운트된 디스크나 추출한 디스크 루트를 선택하세요"
        };
        if (effective == DiscType.Bluray && !blurayAvailable) detection.Text += " · Blu-ray 지원 안 됨";
        if (effective == DiscType.Dvd && !dvdAvailable) detection.Text += " · DVD 지원 안 됨";
        if (!blurayAvailable && !dvdAvailable) detection.Text = "불러온 FFmpeg 빌드에서 Blu-ray와 DVD 재생을 모두 사용할 수 없습니다.";
    }

    static bool Number(string text, int min, int max, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    void Accept()
    {
        InspectLocation();
        error.Text = "";
        if (discRoot == null) { error.Text = "존재하는 디스크 위치를 선택하세요."; return; }
        var selected = EffectiveType;
        if (selected == DiscType.Auto) { error.Text = "디스크 종류를 직접 선택하세요."; return; }
        if (selected == DiscType.Bluray && !blurayAvailable || selected == DiscType.Dvd && !dvdAvailable)
        { error.Text = "불러온 FFmpeg 빌드가 이 디스크 종류를 지원하지 않습니다."; return; }
        if (selected == DiscType.Bluray && !Directory.Exists(discRoot)) { error.Text = "Blu-ray ISO 이미지는 먼저 Windows에서 마운트하세요."; return; }
        if (Directory.Exists(discRoot) && !Directory.Exists(Path.Combine(discRoot, selected == DiscType.Bluray ? "BDMV" : "VIDEO_TS")))
        { error.Text = "선택한 폴더에 필요한 디스크 구조가 없습니다."; return; }
        if (!Number(angle.Text, 1, selected == DiscType.Bluray ? 255 : 9, out int a)) { error.Text = "올바른 앵글 번호를 입력하세요 (1부터 시작)."; return; }
        if (!Number(chapter.Text, 1, 65534, out int c)) { error.Text = "올바른 챕터 번호를 입력하세요 (1부터 시작)."; return; }

        if (selected == DiscType.Bluray)
        {
            string choice = playlist.Text.Trim();
            int p = -1;
            if (choice.Length != 0 && !Number(choice, 0, 99999, out p))
            { error.Text = "MPLS 재생목록 번호(0–99999)를 입력하거나, 비워 두어 자동으로 선택하세요."; return; }
            var selectedPlaylists = playlists.SelectedItems.Cast<FlyleafMplsReader.Playlist>().OrderBy(item => item.Number).ToArray();
            Inputs = selectedPlaylists.Length == 0 ? [FlyleafDiscInput.BuildBluray(discRoot, p, a, c)]
                : selectedPlaylists.Select(item => FlyleafDiscInput.BuildBluray(discRoot, item.Number, a, c)).ToArray();
        }
        else
        {
            if (!Number(title.Text, 1, 99, out int t)) { error.Text = "DVD 타이틀 번호(1–99)를 입력하세요."; return; }
            Inputs = [FlyleafDiscInput.BuildDvd(discRoot, t, a, c)];
        }
        // The current fmt:// parser uses the first ampersand as the options delimiter.
        if (Inputs.Any(input => input.StartsWith("fmt://", StringComparison.Ordinal)) && discRoot.Contains('&'))
        { error.Text = "&가 들어간 디스크 경로는 형식 옵션과 함께 쓸 수 없습니다. 다른 경로를 선택하세요."; Inputs = []; return; }
        DialogResult = true;
    }
}
