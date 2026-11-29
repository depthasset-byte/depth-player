using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;
/// <summary>Compact editors shared by subtitle appearance and OSD preferences.</summary>
public abstract class FlyleafTextOptionsEditor : StackPanel
{
    readonly List<Action> refreshers = [];
    readonly List<Action> discardDrafts = [];
    readonly TextBlock error = ValidationMessage();
    protected bool Updating;
    protected void Begin() { Children.Clear(); refreshers.Clear(); discardDrafts.Clear(); error.Text = ""; }
    protected void DiscardDrafts() { foreach (var discard in discardDrafts) discard(); error.Text = ""; }
    protected void Finish() { Children.Add(error); Refresh(); }
    protected void Refresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        Updating = true; try { foreach (var refresh in refreshers) refresh(); } finally { Updating = false; }
    }
    protected void Changed(object? sender, PropertyChangedEventArgs e) => Refresh();
    protected void Apply(Action action)
    {
        try { action(); error.Text = ""; Refresh(); } catch (Exception ex) { error.Text = ex.Message; }
    }
    protected void Row(string title, FrameworkElement editor)
    {
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new() { MaxWidth = editor.MaxWidth });
        var label = Text(title, true); label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(label); Grid.SetColumn(editor, 1); row.Children.Add(editor);
        Children.Add(FlyleafSettingsSearch.Label(row, title));
    }
    protected TextBox Entry(string title, Func<string> read, Action<string> write, double width = 90)
        => Entry(title, read, write, out _, width);

    TextBox Entry(string title, Func<string> read, Action<string> write, out Action<string> choose, double width)
    {
        var input = new TextBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
        input.SetResourceReference(StyleProperty, "FlyleafME.InputStyle");
        bool dirty = false;
        discardDrafts.Add(() => dirty = false);
        input.TextChanged += (_, _) => { if (!Updating) dirty = true; };
        void Commit() { if (!dirty || Updating) return; Apply(() => { write(input.Text); dirty = false; }); }
        choose = value => { input.Text = value; Commit(); };
        input.LostKeyboardFocus += (_, _) => Commit(); input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        refreshers.Add(() => { if (!dirty && !input.IsKeyboardFocusWithin) input.Text = read(); });
        Row(title, input); return input;
    }
    protected void Number(string title, Func<double> read, Action<double> write)
        => Entry(title, () => read().ToString("0.###", CultureInfo.CurrentCulture), text =>
        { if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)) throw new ArgumentException("숫자를 입력하세요."); write(value); }, 76);
    protected void Toggle(string title, Func<bool> read, Action<bool> write)
    {
        var check = new CheckBox { Content = title, Margin = new Thickness(0, 6, 0, 6) }; check.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
        check.Click += (_, _) => { if (!Updating) Apply(() => write(check.IsChecked == true)); };
        refreshers.Add(() => check.IsChecked = read()); Children.Add(check);
    }
    protected void Choice<T>(string title, IEnumerable<T> choices, Func<T> read, Action<T> write)
    {
        var select = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 190 };
        select.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        select.SelectionChanged += (_, _) => { if (!Updating && select.SelectedItem is T item) Apply(() => write(item)); };
        refreshers.Add(() => select.SelectedItem = read()); Row(title, select);
    }
    protected void Color(string title, Func<string> read, Action<string> write)
    {
        var input = Entry(title, read, write, out var choose, 108);
        input.ToolTip = "#RRGGBB 또는 #AARRGGBB · 알파 값이 투명도를 정합니다";
        var row = (Grid)Children[^1]; row.Children.Remove(input);
        var body = new StackPanel { Orientation = Orientation.Horizontal };
        var swatch = FlyleafColorPicker.Swatch(title, out var chip);
        body.Children.Add(input); body.Children.Add(swatch); Grid.SetColumn(body, 1); row.Children.Add(body);
        refreshers.Add(() => chip.Background = FlyleafTextValues.Brush(read()));
        swatch.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = swatch, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.SetResourceReference(StyleProperty, "FlyleafME.ThemeContextMenuStyle");
            var picker = new MenuItem { Header = "색 선택…" };
            picker.Click += (_, _) =>
            {
                menu.IsOpen = false;
                var current = (System.Windows.Media.Color)ColorConverter.ConvertFromString(read());
                if (FlyleafColorPicker.Pick(Window.GetWindow(swatch), current) is { } color && input.IsLoaded)
                    choose(color.ToString());
            };
            menu.Items.Add(picker);
            menu.Items.Add(new Separator());
            foreach (var (name, value) in new[] { ("흰색", "#FFFFFFFF"), ("검은색", "#FF000000"), ("노란색", "#FFFFFF00"), ("따뜻한 흰색", "#FFFFE8C0"), ("청록색", "#FF80E8FF"), ("투명", "#00000000") })
            {
                var item = new MenuItem { Header = name, Icon = new Border { Width = 14, Height = 14, Background = FlyleafTextValues.Brush(value), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) } };
                item.Click += (_, _) => choose(value); menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
    }
    protected void RefreshWith(Action action) => refreshers.Add(action);
}
public sealed class FlyleafSubtitleAppearanceEditor : FlyleafTextOptionsEditor
{
    public static readonly DependencyProperty OptionsProperty = DependencyProperty.Register(nameof(Options), typeof(FlyleafSubtitleOptions), typeof(FlyleafSubtitleAppearanceEditor), new PropertyMetadata(null, OptionsChanged));
    public FlyleafSubtitleOptions? Options { get => (FlyleafSubtitleOptions?)GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    internal bool ShowResetButton { get; init; } = true;
    static readonly Lazy<string[]> fonts = new(() => Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(f => f).ToArray());
    static void OptionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (FlyleafSubtitleAppearanceEditor)d;
        if (e.OldValue is FlyleafSubtitleOptions old) PropertyChangedEventManager.RemoveHandler(old, editor.Changed, "");
        if (e.NewValue is FlyleafSubtitleOptions current) PropertyChangedEventManager.AddHandler(current, editor.Changed, "");
        editor.Build();
    }
    void Build()
    {
        Begin(); if (Options is not { } o) return;
        var font = new ComboBox { ItemsSource = fonts.Value, IsEditable = true, IsTextSearchEnabled = true, MaxWidth = 260 };
        font.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        void CommitFont() { if (!Updating && font.Text != o.FontFamily) Apply(() => o.FontFamily = font.Text); }
        font.LostKeyboardFocus += (_, _) => CommitFont();
        font.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitFont(); e.Handled = true; } };
        font.SelectionChanged += (_, _) => { if (!Updating && font.SelectedItem is string family) Apply(() => o.FontFamily = family); };
        RefreshWith(() => { if (!font.IsKeyboardFocusWithin) font.Text = o.FontFamily; }); Row("글꼴", font);
        Number("크기", () => o.FontSize, v => o.FontSize = v);
        Toggle("굵게", () => o.Bold, v => o.Bold = v); Toggle("기울임꼴", () => o.Italic, v => o.Italic = v);
        var bold = (CheckBox)Children[^2]; var italic = (CheckBox)Children[^1];
        Children.Remove(bold); Children.Remove(italic); bold.Margin = new Thickness(0, 6, 12, 6);
        var styles = new StackPanel { Orientation = Orientation.Horizontal }; styles.Children.Add(bold); styles.Children.Add(italic); Row("스타일", styles);
        Color("글자 색", () => o.Color, v => o.Color = v);
        Color("외곽선 색", () => o.OutlineColor, v => o.OutlineColor = v);
        Number("외곽선", () => o.OutlineThickness, v => o.OutlineThickness = v);
        Number("아래쪽 여백", () => o.BottomOffset, v => o.BottomOffset = v);
        Toggle("영상 영역 안에 표시", () => o.WithinVideo, v => o.WithinVideo = v);
        Children.Add(Text("크기, 외곽선, 여백은 재생 영역 크기에 맞춰 조정됩니다. 텍스트 자막에만 적용되며 비트맵 자막은 원래 모양을 유지합니다.", true));
        var preview = new FlyleafSubtitleText { Text = "다람쥐 헌 쳇바퀴에 타고파\n자막 모양 미리보기", Options = o, Height = 125 };
        Children.Add(new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 44, 53)), Child = preview, Margin = new Thickness(0, 10, 0, 8), ClipToBounds = true });
        if (ShowResetButton)
        {
            var reset = ResetButton("글자 모양 초기화");
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Click += (_, _) => Reset();
            Children.Add(reset);
        }
        Finish();
    }
    internal void Reset()
    {
        if (Options is not { } o) return;
        DiscardDrafts();
        Apply(() =>
        {
            var defaults = new FlyleafSubtitleOptions();
            o.FontFamily = defaults.FontFamily; o.FontSize = defaults.FontSize; o.Bold = defaults.Bold; o.Italic = defaults.Italic;
            o.Color = defaults.Color; o.OutlineColor = defaults.OutlineColor; o.OutlineThickness = defaults.OutlineThickness; o.BottomOffset = defaults.BottomOffset; o.WithinVideo = defaults.WithinVideo;
        });
    }
}
public sealed class FlyleafOSDOptionsEditor : FlyleafTextOptionsEditor
{
    sealed record PositionChoice(FlyleafOSDPosition Value, string Name) { public override string ToString() => Name; }
    sealed record PolicyChoice(FlyleafVisibilityPolicy Value, string Name) { public override string ToString() => Name; }
    public static readonly DependencyProperty OptionsProperty = DependencyProperty.Register(nameof(Options), typeof(FlyleafOSDOptions), typeof(FlyleafOSDOptionsEditor), new PropertyMetadata(null, OptionsChanged));
    public FlyleafOSDOptions? Options { get => (FlyleafOSDOptions?)GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public bool ShowResetButton { get; init; } = true;
    public event EventHandler? PreviewRequested;
    static void OptionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (FlyleafOSDOptionsEditor)d;
        if (e.OldValue is FlyleafOSDOptions old) PropertyChangedEventManager.RemoveHandler(old, editor.Changed, "");
        if (e.NewValue is FlyleafOSDOptions current) PropertyChangedEventManager.AddHandler(current, editor.Changed, "");
        editor.Build();
    }
    void Build()
    {
        Begin(); if (Options is not { } o) return;
        Toggle("동작 메시지 표시", () => o.Enabled, v => o.Enabled = v);
        Toggle("재생 상태 표시", () => o.ShowStatus, v => o.ShowStatus = v);
        Toggle("오류 메시지 표시", () => o.ShowErrors, v => o.ShowErrors = v);
        var policies = Enum.GetValues<FlyleafVisibilityPolicy>().Select(p => new PolicyChoice(p, p switch { FlyleafVisibilityPolicy.Auto => "자동", FlyleafVisibilityPolicy.Always => "항상", FlyleafVisibilityPolicy.Never => "안 함", _ => p.ToString() })).ToArray();
        Choice("시간 표시", policies, () => policies.Single(p => p.Value == o.TimeDisplay), v => o.TimeDisplay = v.Value);
        Children.Add(Text("'자동'은 재생 바가 숨겨져 있을 때 마우스·키보드 조작이나 탐색 중에 재생 시간을 표시합니다. 정지 이미지에는 재생 시간이 없습니다. 녹화 중에는 별도의 REC 표시가 나타납니다.", true));
        Toggle("밀리초 표시", () => o.ShowMilliseconds, v => o.ShowMilliseconds = v);
        Choice("재생목록 표시", policies, () => policies.Single(p => p.Value == o.QueueDisplay), v => o.QueueDisplay = v.Value);
        Children.Add(Text("'자동'은 조작 중이거나 항목이 바뀔 때 잠시 재생목록 위치와 제목을 표시합니다. '항상'은 계속 표시하고 '안 함'은 숨깁니다. 항목이 두 개 이상인 재생목록만 표시됩니다.", true));
        Number("표시 시간 · 초", () => o.DurationSeconds, v => o.DurationSeconds = v);
        Children.Add(Text("표시 시간은 일정 시간 동안 나타나는 동작·상태 메시지와 자동 재생목록 알림에 적용되며, 진행 중인 재생 작업이나 오류에는 적용되지 않습니다.", true));
        Number("글자 크기", () => o.FontSize, v => o.FontSize = v);
        var positions = Enum.GetValues<FlyleafOSDPosition>().Select(p => new PositionChoice(p, FlyleafPluginOptionDescriptions.Label(p.ToString()))).ToArray();
        Choice("메시지 위치", positions, () => positions.Single(p => p.Value == o.Position), v => o.Position = v.Value);
        Choice("시계 / 재생목록 위치", positions, () => positions.Single(p => p.Value == o.ClockPosition), v => o.ClockPosition = v.Value);
        Children.Add(Text("메시지 위치는 상태·동작 메시지에 적용되며 각각 따로 표시됩니다. 재생목록 정보, 시계, 녹화 표시는 같은 모서리를 함께 씁니다. 오류는 항상 가운데에 표시되며, 일시적인 오류는 7초 뒤나 복구되면 사라집니다. 재생을 막는 오류는 복구되거나 닫을 때까지 남아 있습니다.", true));
        var preview = Button("메시지 미리보기"); preview.HorizontalAlignment = HorizontalAlignment.Left; preview.Margin = new Thickness(0, 8, 0, 0);
        RefreshWith(() => preview.IsEnabled = o.Enabled);
        preview.Click += (_, _) => PreviewRequested?.Invoke(this, EventArgs.Empty); Children.Add(preview);
        if (ShowResetButton)
        {
            var reset = ResetButton("메시지 설정 초기화");
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Margin = new Thickness(0, 8, 0, 0);
            reset.Click += (_, _) => Reset();
            Children.Add(reset);
        }
        Finish();
    }
    public void Reset()
    {
        if (Options is not { } o) return;
        DiscardDrafts();
        Apply(() =>
        {
            var defaults = new FlyleafOSDOptions();
            o.Enabled = defaults.Enabled;
            o.DurationSeconds = defaults.DurationSeconds;
            o.FontSize = defaults.FontSize;
            o.Position = defaults.Position;
            o.ClockPosition = defaults.ClockPosition;
            o.ShowStatus = defaults.ShowStatus;
            o.ShowErrors = defaults.ShowErrors;
            o.TimeDisplay = defaults.TimeDisplay;
            o.ShowMilliseconds = defaults.ShowMilliseconds;
            o.QueueDisplay = defaults.QueueDisplay;
        });
    }
}
