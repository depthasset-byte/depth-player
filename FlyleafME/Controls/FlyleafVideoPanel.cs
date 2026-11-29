using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using FlyleafLib.MediaFramework.MediaRenderer;
using FlyleafLib.MediaPlayer;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;
using static FlyleafLib.MediaFramework.MediaContext.DecoderContext;

namespace Flyleaf.Controls.WPF;

/// <summary>Tracks, framing, processing, picture filters and panoramic video controls.</summary>
public sealed class FlyleafVideoPanel : StackPanel
{
    public static readonly DependencyProperty ContextProperty = DependencyProperty.Register(
        nameof(Context), typeof(FlyleafPanelContext), typeof(FlyleafVideoPanel),
        new PropertyMetadata(null, (d, _) => { if (((FlyleafVideoPanel)d).IsLoaded) ((FlyleafVideoPanel)d).Attach(); }));
    public FlyleafPanelContext? Context { get => (FlyleafPanelContext?)GetValue(ContextProperty); set => SetValue(ContextProperty, value); }

    readonly CheckBox enabled = Check("영상 사용");
    readonly CheckBox hflip = Check("좌우 뒤집기");
    readonly CheckBox vflip = Check("상하 뒤집기");
    readonly CheckBox panorama = Check("360° 투영 사용");
    readonly Button capture = Button("캡처 장치 선택  ▾");
    readonly Button track = Button("영상 트랙 선택  ▾");
    readonly TextBlock trackCaption = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button sizeMode = Button("창에 맞춤  ▾");
    readonly Button aspect = Button("원본 비율 유지  ▾");
    readonly Button rotation = Button("0°  ▾");
    readonly Button processor = Button("자동  ▾");
    readonly Button deinterlace = Button("자동  ▾");
    readonly Button split = Button("없음  ▾");
    readonly TextBlock details = Text("트랙을 선택하려면 영상을 여세요.", true);
    readonly TextBlock feedback = Text("", true);
    readonly TextBlock effective = Text("사용 중인 프로세서 없음", true);
    readonly TextBox customRatio = Input("16:9");
    readonly StackPanel framing = new();
    readonly StackPanel processing = new();
    readonly StackPanel panoFields = new();
    readonly StackPanel cropFields = new();
    readonly List<NumberField> numbers = [];
    readonly TextBox cropLeft = Input("0"), cropTop = Input("0"), cropRight = Input("0"), cropBottom = Input("0");
    readonly FlyleafVideoFiltersPanel filters = new() { ShowProcessorSelection = false };
    FlyleafPanelContext? observedContext;
    Player? player;
    Renderer? renderer;
    ContextMenu? openMenu;
    CropRect? displayedCrop;
    bool refreshing, refreshQueued;
    const double EditorHeight = 32;
    const double CompactFieldWidth = 76;
    const double StepWidth = 42;

    public FlyleafVideoPanel()
    {
        enabled.Content = "영상";
        track.Content = trackCaption;
        var header = new DockPanel(); enabled.Margin = new Thickness(0, 0, 12, 0); enabled.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(enabled, Dock.Left); header.Children.Add(enabled); header.Children.Add(track);
        Children.Add(header); Children.Add(details); Children.Add(feedback);
        Children.Add(Section("캡처 입력", capture));
        var picture = new StackPanel();
        var panoBody = new StackPanel();
        var views = new[] { (Title: "화질", Body: picture), (Title: "화면 구성", Body: framing), (Title: "360°", Body: panoBody) };
        var navigation = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
        var buttons = new List<Button>();
        void Select(int index)
        {
            for (int i = 0; i < views.Length; i++)
            {
                views[i].Body.Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
                buttons[i].SetResourceReference(Control.BackgroundProperty, i == index ? "FlyleafME.SelectionBrush" : "FlyleafME.RaisedSurfaceBrush");
                buttons[i].SetResourceReference(Control.BorderBrushProperty, i == index ? "FlyleafME.AccentBrush" : "FlyleafME.BorderBrush");
            }
        }
        for (int i = 0; i < views.Length; i++)
        {
            int index = i; var button = Button(views[i].Title); button.Margin = new Thickness(0, 0, 5, 4); button.Padding = new Thickness(10, 6, 10, 6);
            button.Click += (_, _) => Select(index); buttons.Add(button); navigation.Children.Add(button);
        }
        Children.Add(navigation); foreach (var view in views) Children.Add(view.Body); Select(0);

        picture.Children.Add(EditorRow("프로세서", processor)); picture.Children.Add(effective);
        filters.SetBinding(FlyleafVideoFiltersPanel.ContextProperty, new Binding(nameof(Context)) { Source = this });
        filters.Margin = new Thickness(0, 10, 0, 0); picture.Children.Add(filters);
        var luminance = new FlyleafLuminancePanel();
        luminance.SetBinding(FlyleafLuminancePanel.ContextProperty, new Binding(nameof(Context)) { Source = this });
        picture.Children.Add(Disclosure("디스플레이 밝기", luminance, luminance.ResetAction));
        processing.Children.Add(EditorRow("디인터레이스", deinterlace));
        deinterlace.ToolTip = "D3D11 처리 방식입니다. 프로세서가 자동이면 이 모드를 쓰기 위해 프로세서가 바뀔 수 있습니다.";
        processing.Children.Add(EditorRow("분할 알파", split));
        picture.Children.Add(Disclosure("디인터레이스 및 알파", processing));

        var resetFraming = RendererAction(ResetButton("화면 구성 기본값 복원"), r =>
        {
            DiscardNumberDrafts(framing);
            displayedCrop = null;
            r.ResetViewport();
        });
        resetFraming.ToolTip = "크기, 화면 비율, 자르기, 이동, 회전, 뒤집기, 확대/축소를 초기화합니다.";
        framing.Children.Add(SectionHeading("화면 구성", resetFraming, topMargin: 4));
        framing.Children.Add(EditorRow("크기", sizeMode));
        framing.Children.Add(EditorRow("화면 비율", aspect));
        customRatio.Width = 100;
        customRatio.HorizontalAlignment = HorizontalAlignment.Left;
        var customRow = EditorRow("사용자 지정 비율", customRatio);
        framing.Children.Add(customRow);
        customRatio.Tag = customRow;
        var zoom = AddNumber(framing, "확대/축소 (%)", r => r.Zoom, (r, v) => r.Zoom = v, v => v >= 1 && v <= 10000, "확대/축소 비율은 1에서 10,000 사이로 입력하세요.");
        zoom.Tools(Step("−", "축소", r => r.Zoom = Math.Max(1, r.Zoom - (player?.Config.Video.ZoomOffset ?? 10))),
            Step("+", "확대", r => r.ZoomIn()));
        var panX = AddNumber(framing, "가로 이동", r => r.PanXOffset, (r, v) => r.PanXOffset = v, v => v >= -10 && v <= 10, "이동 값은 −10에서 10 사이여야 합니다.");
        var panY = AddNumber(framing, "세로 이동", r => r.PanYOffset, (r, v) => r.PanYOffset = v, v => v >= -10 && v <= 10, "이동 값은 −10에서 10 사이여야 합니다.");
        var recenter = RendererAction(Button("가운데로"), r =>
        {
            panX.Dirty = panY.Dirty = false;
            r.PanXOffset = r.PanYOffset = 0;
            r.ZoomCenter = new Point(0.5, 0.5);
        });
        recenter.ToolTip = "현재 확대 배율에서 화면을 가운데로 맞춥니다.";
        framing.Children.Add(EditorRow("", Inline(recenter)));

        rotation.Width = CompactFieldWidth;
        rotation.Height = rotation.MinHeight = EditorHeight;
        rotation.Padding = new Thickness(7, 4, 7, 4);
        framing.Children.Add(EditorRow("회전", Inline(rotation,
            Step("−90°", "왼쪽으로 90° 회전", r => r.RotateLeft()), Step("+90°", "오른쪽으로 90° 회전", r => r.RotateRight()))));

        hflip.Content = "좌우";
        hflip.ToolTip = "좌우 뒤집기";
        vflip.Content = "상하";
        vflip.ToolTip = "상하 뒤집기";
        framing.Children.Add(EditorRow("뒤집기", Inline(hflip, vflip)));

        cropFields.Children.Add(Row(Labeled("왼쪽", cropLeft), Labeled("위", cropTop)));
        cropFields.Children.Add(Row(Labeled("오른쪽", cropRight), Labeled("아래", cropBottom)));
        var cropApply = Button("자르기 적용"); cropApply.Click += (_, _) => ApplyCrop();
        cropFields.Children.Add(Inline(cropApply));
        var resetCrop = RendererAction(ResetButton("자르기 초기화"), r => { displayedCrop = null; r.Crop = CropRect.Empty; });
        resetCrop.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = cropFields });
        framing.Children.Add(Disclosure("자르기 · 원본 픽셀", cropFields, resetCrop));

        var resetPano = RendererAction(ResetButton("360° 보기 초기화"), r =>
        {
            DiscardNumberDrafts(panoFields);
            r.Pano360.Reset();
        });
        resetPano.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = panoFields });
        panoBody.Children.Add(SectionHeading("360° 보기", resetPano, topMargin: 4));
        panoBody.Children.Add(panorama);
        AddNumber(panoFields, "요 (°)", r => r.Pano360.Yaw, (r, v) => r.Pano360.Yaw = v, _ => true, "유한한 각도를 입력하세요.");
        AddNumber(panoFields, "피치 (°)", r => r.Pano360.Pitch, (r, v) => r.Pano360.Pitch = v, v => v >= -88.2 && v <= 88.2, "피치는 −88.2°에서 88.2° 사이여야 합니다.");
        AddNumber(panoFields, "확대/축소", r => r.Pano360.Zoom, (r, v) => r.Pano360.Zoom = v, v => v >= 0.1 && v <= 2, "투영 확대 배율은 0.1에서 2 사이여야 합니다.");
        AddNumber(panoFields, "시야각 (°)", r => r.Pano360.Fov, (r, v) => r.Pano360.Fov = v, v => v >= 30 && v <= 150, "시야각은 30°에서 150° 사이여야 합니다.");
        panoBody.Children.Add(panoFields);
        panoBody.Children.Add(Text("투영 확대/축소는 화면 구성과 별개입니다. 초기화해도 투영은 켜진 상태로 유지됩니다.", true));

        track.Click += (_, _) => ShowTracks();
        capture.Click += (_, _) => ShowCaptureDevices();
        sizeMode.Click += (_, _) => Choose(sizeMode, new[] { ("창에 맞춤", false), ("원본 크기", true) },
            r => r.OriginalSize, (r, original) => { DiscardNumberDrafts(framing); r.SetOriginalSize(original); });
        aspect.Click += (_, _) => ChooseAspect();
        rotation.Click += (_, _) => Choose(rotation, new[] { ("0°", 0u), ("90°", 90u), ("180°", 180u), ("270°", 270u) }, r => r.Rotation, (r, v) => r.Rotation = v);
        processor.Click += (_, _) => Choose(processor, new[] { ("자동", VideoProcessors.Auto), ("FlyleafVP", VideoProcessors.Flyleaf), ("D3D11VP", VideoProcessors.D3D11), ("소프트웨어 (대체)", VideoProcessors.SwsScale) }, r => r.PreferredVideoProcessor, (r, v) => r.PreferredVideoProcessor = v);
        deinterlace.Click += (_, _) => Choose(deinterlace, new[] { ("자동", DeInterlace.Auto), ("끔 / 프로그레시브", DeInterlace.Progressive), ("상위 필드 우선", DeInterlace.TopField), ("하위 필드 우선", DeInterlace.BottomField) }, r => r.DeInterlace, (r, v) => r.DeInterlace = v);
        split.Click += (_, _) => Choose(split, Enum.GetValues<SplitFrameAlphaPosition>().Select(v => (SplitLabel(v), v)), r => r.SplitFrameAlphaPosition, (r, v) => r.SplitFrameAlphaPosition = v);
        customRatio.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyRatio(); e.Handled = true; } };
        hflip.Click += (_, _) => { if (!refreshing) Change(r => r.HFlip = hflip.IsChecked == true); };
        vflip.Click += (_, _) => { if (!refreshing) Change(r => r.VFlip = vflip.IsChecked == true); };
        panorama.Click += (_, _) => { if (!refreshing) Change(r => r.Pano360.Enabled = panorama.IsChecked == true); };
        Loaded += (_, _) => Attach(); Unloaded += (_, _) => Detach();
    }

    static FrameworkElement Disclosure(string title, UIElement body, Button? reset = null)
    {
        var label = Text(title);
        var expander = new Expander { Header = label, Content = body };
        expander.SetResourceReference(Control.ForegroundProperty, "FlyleafME.TextBrush");
        var section = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        section.Children.Add(expander);
        if (reset != null)
        {
            label.Margin = new Thickness(0, 6, 36, 0);
            reset.HorizontalAlignment = HorizontalAlignment.Right;
            reset.VerticalAlignment = VerticalAlignment.Top;
            reset.Margin = new Thickness(0, 3, 0, 0);
            section.Children.Add(reset);
        }
        return section;
    }
    static Grid EditorRow(string title, FrameworkElement editor)
    {
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(86) }); row.ColumnDefinitions.Add(new());
        var label = Text(title, true); label.Margin = new Thickness(0, 0, 6, 0); label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label); Grid.SetColumn(editor, 1); row.Children.Add(editor); return row;
    }

    static CheckBox Check(string caption)
    {
        var check = new CheckBox { Content = caption, Margin = new Thickness(0, 10, 0, 4) };
        check.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle"); return check;
    }
    static TextBox Input(string value)
    {
        var input = new TextBox { Text = value, MinWidth = 55, VerticalContentAlignment = VerticalAlignment.Center };
        input.SetResourceReference(StyleProperty, "FlyleafME.InputStyle"); return input;
    }
    static StackPanel Labeled(string label, UIElement editor)
    {
        var body = new StackPanel(); body.Children.Add(Text(label, true)); body.Children.Add(editor); return body;
    }
    static Grid Row(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid { Margin = new Thickness(0, 8, 0, 4) };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new());
        right.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }
    static StackPanel Inline(params FrameworkElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var control in controls)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(row.Children.Count == 0 ? 0 : 6, 0, 0, 0);
            row.Children.Add(control);
        }
        return row;
    }

    Button Step(string title, string tooltip, Action<Renderer> action)
    {
        var button = Button(title);
        button.Height = button.MinHeight = EditorHeight;
        button.Width = StepWidth;
        button.Padding = new Thickness(4, 0, 4, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.ToolTip = tooltip;
        return RendererAction(button, action);
    }

    Button RendererAction(Button button, Action<Renderer> action)
    {
        button.Click += (_, _) => Change(action);
        return button;
    }

    static void DiscardNumberDrafts(StackPanel fields)
    {
        foreach (var field in fields.Children.OfType<NumberField>()) field.Dirty = false;
    }
    void Change(Action<Renderer> action)
    {
        if (renderer == null || player is not { IsDisposed: false }) return;
        try { action(renderer); feedback.Text = ""; Refresh(); }
        catch (Exception ex) { feedback.Text = ex.Message; }
    }
    NumberField AddNumber(StackPanel body, string label, Func<Renderer, double> read, Action<Renderer, double> write, Func<double, bool> valid, string error)
    {
        var field = new NumberField(label, read); numbers.Add(field);
        void Apply()
        {
            if (!double.TryParse(field.Input.Text, out var value) || !double.IsFinite(value) || !valid(value)) { feedback.Text = error; return; }
            field.Dirty = false; Change(r => write(r, value)); field.Refresh(renderer, true);
        }
        field.Input.LostKeyboardFocus += (_, _) => { if (field.Dirty) Apply(); };
        field.Input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        body.Children.Add(field); return field;
    }
    sealed class NumberField : Grid
    {
        internal readonly TextBox Input = FlyleafVideoPanel.Input("0");
        readonly Func<Renderer, double> read;
        internal bool Dirty;
        bool updating;
        internal NumberField(string label, Func<Renderer, double> read)
        {
            this.read = read; Margin = new Thickness(0, 5, 0, 5);
            ColumnDefinitions.Add(new() { Width = new GridLength(86) });
            ColumnDefinitions.Add(new() { Width = new GridLength(CompactFieldWidth) }); ColumnDefinitions.Add(new());
            var caption = Text(label, true); caption.VerticalAlignment = VerticalAlignment.Center; caption.Margin = new Thickness(0, 0, 6, 0);
            Input.Width = CompactFieldWidth; Input.Height = EditorHeight;
            Grid.SetColumn(Input, 1); Children.Add(caption); Children.Add(Input);
            Input.TextChanged += (_, _) => { if (!updating) Dirty = true; };
        }
        internal void Tools(params Button[] buttons)
        {
            var body = Inline(buttons);
            body.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(body, 2); Children.Add(body);
        }
        internal void Refresh(Renderer? current, bool force = false)
        {
            IsEnabled = current != null;
            if (force || !Dirty && !Input.IsKeyboardFocusWithin)
            { updating = true; Input.Text = (current == null ? 0 : read(current)).ToString("0.###", CultureInfo.CurrentCulture); updating = false; }
        }
    }

    void Attach()
    {
        Detach(); observedContext = Context;
        if (observedContext != null) observedContext.PropertyChanged += ContextChanged;
        AttachPlayer();
    }
    void Detach()
    {
        if (observedContext != null) observedContext.PropertyChanged -= ContextChanged;
        observedContext = null; DetachPlayer();
    }
    void ContextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(player, observedContext?.Player)) AttachPlayer();
    }
    void DetachRenderer()
    {
        if (renderer != null)
        {
            renderer.PropertyChanged -= RendererChanged; renderer.ViewportChanged -= ViewportChanged;
            renderer.Pano360.PropertyChanged -= RendererChanged;
        }
        renderer = null; displayedCrop = null;
        foreach (var number in numbers) number.Dirty = false;
    }
    void ObserveRenderer()
    {
        var current = player is { IsDisposed: false } ? player.Renderer : null;
        if (ReferenceEquals(current, renderer)) return;
        DetachRenderer(); renderer = current;
        if (renderer != null)
        {
            renderer.PropertyChanged += RendererChanged; renderer.ViewportChanged += ViewportChanged;
            renderer.Pano360.PropertyChanged += RendererChanged;
        }
    }
    void DetachPlayer()
    {
        if (openMenu != null) openMenu.IsOpen = false; openMenu = null;
        DetachRenderer();
        if (player != null)
        {
            player.PropertyChanged -= PlayerChanged; player.Video.PropertyChanged -= VideoChanged;
            player.OpenCompleted -= OpenChanged; player.OpenPlaylistItemCompleted -= OpenChanged;
            player.OpenVideoStreamCompleted -= OpenChanged; player.OpenExternalVideoStreamCompleted -= OpenChanged;
        }
        BindingOperations.ClearBinding(enabled, ToggleButton.IsCheckedProperty); player = null;
    }
    void AttachPlayer()
    {
        DetachPlayer(); player = observedContext?.Player;
        if (player != null)
        {
            player.PropertyChanged += PlayerChanged; player.Video.PropertyChanged += VideoChanged;
            player.OpenCompleted += OpenChanged; player.OpenPlaylistItemCompleted += OpenChanged;
            player.OpenVideoStreamCompleted += OpenChanged; player.OpenExternalVideoStreamCompleted += OpenChanged;
            enabled.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Enabled") { Source = player.Video, Mode = BindingMode.TwoWay });
        }
        displayedCrop = null; feedback.Text = ""; Refresh();
    }
    void PlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Player.Renderer) or nameof(Player.Status) or nameof(Player.CanPlay) or nameof(Player.IsDisposed)) QueueRefresh();
    }
    void VideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(Video.FPSCurrent) or nameof(Video.FramesDisplayed) or nameof(Video.FramesDropped) or nameof(Video.BitRate))) QueueRefresh();
    }
    void RendererChanged(object? sender, PropertyChangedEventArgs e) => QueueRefresh();
    void ViewportChanged(object? sender, EventArgs e) => QueueRefresh();
    void OpenChanged(object? sender, object e)
    {
        var error = e switch { OpenVideoStreamCompletedArgs result => result.Error, OpenExternalVideoStreamCompletedArgs result => result.Error, _ => null };
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsLoaded || !ReferenceEquals(sender, player)) return;
            if (e is OpenVideoStreamCompletedArgs or OpenExternalVideoStreamCompletedArgs) feedback.Text = error ?? "";
            Refresh();
        }));
    }
    void QueueRefresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(QueueRefresh)); return; }
        if (refreshQueued) return; refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() => { refreshQueued = false; if (IsLoaded) Refresh(); }));
    }
    void Refresh()
    {
        ObserveRenderer(); refreshing = true;
        var available = player is { IsDisposed: false };
        enabled.IsEnabled = available;
        capture.IsEnabled = available && Context?.MediaElement != null;
        track.IsEnabled = available && (player!.Video.Streams.Count > 0 || player.Playlist.Selected?.ExternalVideoStreams.Count > 0);
        trackCaption.Text = available && player!.Video.IsOpened ? $"{player.Video.Height}p · {player.Video.Codec}  ▾" : "영상 트랙 선택  ▾";
        processor.IsEnabled = renderer != null;
        details.Text = available && player!.Video.IsOpened ? $"{player.Video.Width} × {player.Video.Height} · {player.Video.FPS:0.###} fps" : "트랙을 선택하려면 영상을 여세요.";
        framing.IsEnabled = processing.IsEnabled = panorama.IsEnabled = renderer != null;
        cropFields.IsEnabled = available && player!.Video.IsOpened && renderer != null;
        panoFields.IsEnabled = renderer?.Pano360.Enabled == true;
        foreach (var number in numbers) number.Refresh(renderer);
        bool originalSize = renderer?.OriginalSize == true;
        sizeMode.IsEnabled = available && player!.Video.IsOpened && renderer != null;
        sizeMode.Content = originalSize ? "원본 크기  ▾" : "창에 맞춤  ▾";
        aspect.IsEnabled = !originalSize;
        if (customRatio.Tag is FrameworkElement customEditor)
            customEditor.Visibility = !originalSize && renderer?.AspectRatio == AspectRatio.Custom ? Visibility.Visible : Visibility.Collapsed;
        aspect.Content = $"{(renderer == null ? "원본 비율 유지" : AspectLabel(renderer.AspectRatio))}  ▾";
        rotation.Content = $"{renderer?.Rotation ?? 0}°  ▾";
        processor.Content = $"{ProcessorName(renderer?.PreferredVideoProcessor ?? VideoProcessors.Auto)}  ▾";
        deinterlace.Content = (renderer?.DeInterlace switch { DeInterlace.Progressive => "끔 / 프로그레시브", DeInterlace.TopField => "상위 필드 우선", DeInterlace.BottomField => "하위 필드 우선", _ => "자동" }) + "  ▾";
        split.Content = $"{SplitLabel(renderer?.SplitFrameAlphaPosition ?? SplitFrameAlphaPosition.None)}  ▾";
        effective.Text = available && player!.Video.IsOpened && renderer != null ? $"사용 중인 프로세서: {ProcessorName(renderer.VideoProcessor)}" : "사용 중인 프로세서 없음";
        if (!customRatio.IsKeyboardFocusWithin) customRatio.Text = renderer?.AspectRatioCustom.ToString() ?? "16:9";
        var crop = renderer?.Crop ?? CropRect.Empty;
        if (displayedCrop != crop)
        {
            foreach (var entry in new[] { (cropLeft, crop.Left), (cropTop, crop.Top), (cropRight, crop.Right), (cropBottom, crop.Bottom) })
                entry.Item1.Text = entry.Item2.ToString(CultureInfo.CurrentCulture);
            displayedCrop = crop;
        }
        hflip.IsChecked = renderer?.HFlip == true; vflip.IsChecked = renderer?.VFlip == true; panorama.IsChecked = renderer?.Pano360.Enabled == true;
        refreshing = false;
    }
    void ApplyRatio()
    {
        var text = customRatio.Text.Replace('/', ':'); var parts = text.Split(':');
        if (parts.Length is < 1 or > 2 || !double.TryParse(parts[0], out var numerator) || !double.IsFinite(numerator) || numerator <= 0)
        { feedback.Text = "16:9나 1.85처럼 양수 비율을 입력하세요."; return; }
        double denominator = 1;
        if (parts.Length == 2 && (!double.TryParse(parts[1], out denominator) || !double.IsFinite(denominator) || denominator <= 0))
        { feedback.Text = "16:9나 1.85처럼 양수 비율을 입력하세요."; return; }
        if (!double.IsFinite(numerator / denominator) || numerator / denominator <= 0) { feedback.Text = "비율이 지원 범위를 벗어났습니다."; return; }
        Change(r => { r.AspectRatioCustom = new AspectRatio(numerator, denominator); r.AspectRatio = AspectRatio.Custom; });
    }
    static string ProcessorName(VideoProcessors value) => value switch
    {
        VideoProcessors.Flyleaf => "FlyleafVP", VideoProcessors.D3D11 => "D3D11VP",
        VideoProcessors.SwsScale => "소프트웨어 (대체)", _ => "자동"
    };
    void ApplyCrop()
    {
        if (player?.Video.IsOpened != true || renderer == null) return;
        var bounds = renderer.GetCropBounds();
        var minWidth = renderer.SplitFrameAlphaPosition is SplitFrameAlphaPosition.Left or SplitFrameAlphaPosition.Right ? 2L : 1L;
        var minHeight = renderer.SplitFrameAlphaPosition is SplitFrameAlphaPosition.Top or SplitFrameAlphaPosition.Bottom ? 2L : 1L;
        if (!uint.TryParse(cropLeft.Text, out var left) || !uint.TryParse(cropTop.Text, out var top) || !uint.TryParse(cropRight.Text, out var right) || !uint.TryParse(cropBottom.Text, out var bottom)
            || (long)left + right + minWidth > bounds.Width || (long)top + bottom + minHeight > bounds.Height)
        { feedback.Text = "0 이상의 정수 픽셀을 입력하고, 너비와 높이가 최소 1픽셀은 남도록 하세요."; return; }
        displayedCrop = null;
        Change(r => r.Crop = new CropRect(top, left, bottom, right));
    }
    ContextMenu Menu(Button anchor)
    {
        if (openMenu != null) openMenu.IsOpen = false;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxHeight = 360 }; openMenu = menu;
        menu.SetResourceReference(StyleProperty, "FlyleafME.ThemeContextMenuStyle");
        IDisposable? hold = null;
        menu.Opened += (_, _) => hold = FlyleafPopupActivity.Hold(player);
        menu.Closed += (_, _) => { hold?.Dispose(); hold = null; };
        return menu;
    }
    void ShowCaptureDevices()
    {
        if (player is not { IsDisposed: false } target || Context?.MediaElement is not { } owner) return;
        var menu = Menu(capture);
        owner.PopulateCaptureDeviceMenu(menu, target, video: true);
        menu.IsOpen = true;
    }
    void ShowTracks()
    {
        if (player is not { IsDisposed: false } target) return;
        var menu = Menu(track);
        FlyleafTrackMenus.AddVideoTracks(menu, target, () => ReferenceEquals(player, target), () => feedback.Text = "영상 여는 중…");
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }
    void ChooseAspect() => Choose(aspect, AspectRatio.AspectRatios.Select(v => (AspectLabel(v), v)), r => r.AspectRatio, (r, v) => r.AspectRatio = v);
    static string AspectLabel(AspectRatio ratio) =>
        ratio.Equals(AspectRatio.Keep) ? "원본 비율 유지" : ratio.Equals(AspectRatio.Fill) ? "창에 맞춤 (늘리기)" :
        ratio.Equals(AspectRatio.Custom) ? "사용자 지정" : ratio.ToString();
    static string SplitLabel(SplitFrameAlphaPosition position) => position switch
    {
        SplitFrameAlphaPosition.Top => "위", SplitFrameAlphaPosition.Left => "왼쪽",
        SplitFrameAlphaPosition.Bottom => "아래", SplitFrameAlphaPosition.Right => "오른쪽", _ => "없음"
    };
    void Choose<T>(Button anchor, IEnumerable<(string Label, T Value)> choices, Func<Renderer, T> read, Action<Renderer, T> write)
    {
        if (renderer is not { } current) return;
        var menu = Menu(anchor);
        foreach (var (label, value) in choices)
        {
            var item = new MenuItem { Header = label, IsChecked = EqualityComparer<T>.Default.Equals(read(current), value) };
            item.SetResourceReference(StyleProperty, "FlyleafME.ThemeMenuItemStyle");
            item.Click += (_, _) => { if (ReferenceEquals(current, renderer)) Change(r => write(r, value)); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
