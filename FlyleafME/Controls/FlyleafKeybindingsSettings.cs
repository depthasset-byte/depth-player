using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FlyleafLib.MediaPlayer;
using PlayerKeyBinding = FlyleafLib.MediaPlayer.KeyBinding;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;
public sealed class FlyleafKeybindingsSettings : FlyleafSettingsEditor
{
    public IReadOnlyDictionary<string, FlyleafShortcutGesture> CustomDefaults { get; init; } = new Dictionary<string, FlyleafShortcutGesture>();
    sealed record ActionChoice(KeyBindingAction Action, string Label)
    {
        public override string ToString() => Label;
    }
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Playback;
    protected override void Build()
    {
        BeginPage("단축키");
        if (player is not { } target) return;
        BuildBindings(target.Config.Playback.KeyBindings, Context?.UIConfig?.Mouse);
    }
    internal void BuildBindings(KeysConfig keys, FlyleafMouseOptions? mouse)
    {
        var defaults = new KeysConfig(); defaults.LoadDefault();
        Children.Add(Text("라이브러리, 컨트롤 및 등록된 앱 동작입니다. 단축키 입력란을 선택하고 새 조합을 누르세요. Tab은 포커스 이동, Escape는 입력 취소입니다. Windows 키 조합은 지원하지 않습니다.", true));
        var error = ValidationMessage(); Children.Add(error);
        var rows = new StackPanel(); Children.Add(rows);
        void Display()
        {
            var configuredDefaults = FlyleafSettingsReset.GetDefaults(this).Playback.KeyBindings;
            rows.Children.Clear();
            foreach (var section in keys.Keys.GroupBy(b => b.Action != KeyBindingAction.Custom ? "라이브러리 동작" : FlyleafControlKeybindings.Defaults.ContainsKey(b.ActionName ?? "") ? "컨트롤 동작" : "앱 동작").OrderBy(g => g.Key))
            {
                var heading = Text(section.Key); heading.FontWeight = FontWeights.SemiBold; heading.Margin = new Thickness(0, 18, 0, 6); rows.Children.Add(heading);
                foreach (var binding in section.OrderBy(ActionLabel, StringComparer.CurrentCultureIgnoreCase))
                {
                    var row = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                    var label = Text(ActionLabel(binding)); label.Width = 210; label.ToolTip = binding.ActionName;
                    var field = CaptureField(gesture =>
                    {
                        if (gesture.Conflict(keys.Keys, binding) is { } other) return $"이미 '{ActionLabel(other)}'에 지정되어 있습니다.";
                        Run(() => gesture.Apply(binding)); return null;
                    }, () => FlyleafShortcutGesture.From(binding), error);
                    var release = new CheckBox { Content = "뗄 때", ToolTip = "키를 누를 때가 아니라 뗄 때 실행", IsChecked = binding.IsKeyUp, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                    release.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
                    release.Click += (_, _) => Run(() => binding.IsKeyUp = release.IsChecked == true);
                    var clear = IconButton("\uE74D", ActionLabel(binding) + " 지정 해제"); clear.Margin = new Thickness(4, 0, 0, 0);
                    clear.Click += (_, _) => { Run(() => binding.Key = Key.None); Display(); };
                    var controls = new StackPanel { Orientation = Orientation.Horizontal };
                    controls.Children.Add(field); controls.Children.Add(release); controls.Children.Add(clear);
                    row.Children.Add(label); row.Children.Add(controls);
                    FlyleafShortcutGesture? Original(KeysConfig resetKeys)
                    {
                        var resetBindings = resetKeys.Keys ?? defaults.Keys;
                        if (binding.Action == KeyBindingAction.Custom)
                        {
                            var match = resetBindings.FirstOrDefault(b => b.Action == binding.Action && b.ActionName == binding.ActionName);
                            return match != null ? FlyleafShortcutGesture.From(match) : FlyleafControlKeybindings.Defaults.GetValueOrDefault(binding.ActionName ?? "") ?? CustomDefaults.GetValueOrDefault(binding.ActionName ?? "");
                        }
                        int index = keys.Keys.Where(b => b.Action == binding.Action).ToList().IndexOf(binding);
                        var baseline = resetBindings.Where(b => b.Action == binding.Action).ElementAtOrDefault(index)
                            ?? defaults.Keys.Where(b => b.Action == binding.Action).ElementAtOrDefault(index);
                        return baseline == null ? null : FlyleafShortcutGesture.From(baseline);
                    }
                    if (Original(configuredDefaults) != null)
                    {
                        var reset = ResetButton(ActionLabel(binding) + " 초기화"); reset.Margin = new Thickness(4, 0, 0, 0);
                        reset.Click += (_, _) =>
                        {
                            var original = Original(FlyleafSettingsReset.GetDefaults(this).Playback.KeyBindings);
                            if (original == null) return;
                            if (original.Conflict(keys.Keys, binding) is { } other) { error.Text = $"기본 단축키가 '{ActionLabel(other)}'에 지정되어 있습니다. 먼저 지정을 해제하세요."; return; }
                            Run(() => original.Apply(binding)); error.Text = ""; Display();
                        };
                        controls.Children.Add(reset);
                    }
                    rows.Children.Add(FlyleafSettingsSearch.Label(row, ActionLabel(binding)));
                }
            }
        }
        Display();
        var add = Group("단축키 추가", null);
        add.Children.Add(Text("빠진 라이브러리 동작을 추가하거나 기존 동작에 단축키를 하나 더 지정합니다. 먼저 키를 입력한 뒤 추가를 누르세요.", true));
        var available = Enum.GetValues<KeyBindingAction>().Where(a => a != KeyBindingAction.Custom &&
            !(a == KeyBindingAction.OpenPrevItem && keys.Exists("control.navigation.previous")) &&
            !(a == KeyBindingAction.OpenNextItem && keys.Exists("control.navigation.next")) &&
            !(a == KeyBindingAction.OpenFromFileDialog && keys.Exists("app.open")) &&
            !(a == KeyBindingAction.OpenFromClipboard && keys.Exists("app.paste"))).ToArray();
        var actionChoices = available.Select(action => new ActionChoice(action, FlyleafPluginOptionDescriptions.Label(action.ToString()))).ToArray();
        var selection = new ComboBox
        {
            ItemsSource = actionChoices, DisplayMemberPath = "Label", SelectedValuePath = "Action",
            SelectedValue = KeyBindingAction.TogglePlayPause, Width = 210,
            Margin = new Thickness(0, 0, 6, 4), ToolTip = "라이브러리 동작"
        };
        selection.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        FlyleafShortcutGesture? draft = null;
        var commit = IconButton("", "단축키 추가"); commit.IsEnabled = false; commit.Margin = new Thickness(4, 0, 0, 0);
        var shortcut = CaptureField(gesture =>
        {
            if (gesture.Conflict(keys.Keys) is { } other) return $"이미 '{ActionLabel(other)}'에 지정되어 있습니다.";
            draft = gesture; commit.IsEnabled = true; return null;
        }, () => draft, error);
        var capture = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        capture.Children.Add(shortcut); capture.Children.Add(commit);
        var addRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        addRow.Children.Add(selection); addRow.Children.Add(capture); add.Children.Add(addRow);
        commit.Click += (_, _) =>
        {
            if (draft is not { } gesture || selection.SelectedValue is not KeyBindingAction action) return;
            if (gesture.Conflict(keys.Keys) is { } other) { error.Text = $"이미 '{ActionLabel(other)}'에 지정되어 있습니다."; return; }
            Run(() =>
            {
                keys.Add(gesture.Key, action, gesture.Alt, gesture.Ctrl, gesture.Shift);
                draft = null; commit.IsEnabled = false; shortcut.Text = "단축키 입력…"; error.Text = ""; Display();
            });
        };
        if (mouse != null)
        {
            Observe(mouse);
            var section = Group("마우스 동작", () =>
            {
                var baseline = new FlyleafMouseOptions();
                mouse.Bindings = baseline.Bindings; mouse.PanOnCtrlDrag = baseline.PanOnCtrlDrag;
                mouse.ZoomOnCtrlWheel = baseline.ZoomOnCtrlWheel; mouse.RotateOnShiftWheel = baseline.RotateOnShiftWheel;
                mouse.FullscreenOnDoubleClick = baseline.FullscreenOnDoubleClick;
            });
            var choices = new[] { (AvailableWindows.None, "끔"), (AvailableWindows.Surface, "영상 화면"), (AvailableWindows.Overlay, "오버레이"), (AvailableWindows.Both, "영상 + 오버레이") };
            Choice(section, "기본 마우스 제스처", () => mouse.Bindings, v => mouse.Bindings = v, choices);
            Choice(section, "화면 이동 · Ctrl + 왼쪽 드래그", () => mouse.PanOnCtrlDrag, v => mouse.PanOnCtrlDrag = v, choices);
            Choice(section, "확대/축소 · Ctrl + 휠", () => mouse.ZoomOnCtrlWheel, v => mouse.ZoomOnCtrlWheel = v, choices);
            Choice(section, "회전 · Shift + 휠", () => mouse.RotateOnShiftWheel, v => mouse.RotateOnShiftWheel = v, choices);
            Choice(section, "전체 화면 · 더블클릭", () => mouse.FullscreenOnDoubleClick, v => mouse.FullscreenOnDoubleClick = v, choices);
            section.Children.Add(Text("기본 제스처 설정은 화면 이동, 확대/축소, 회전, 360° 마우스 탐색을 함께 켜고 끕니다. 전체 화면은 컨트롤의 더블클릭 처리를 사용합니다. 이 설정을 유지하려면 앱 설정에서 UI/창 기본값을 저장하세요.", true));
        }
        Refresh();
    }
    static string ActionLabel(PlayerKeyBinding binding) => binding.ActionName switch
    {
        "app.open" => "미디어 열기",
        "app.paste" => "미디어 입력 붙여넣기",
        "app.newWindow" => "새 창",
        "app.closeWindow" => "창 닫기",
        "app.playlist" => "재생목록 보이기/숨기기",
        "app.deleteFile" => "보던 파일 삭제 (휴지통)",
        "app.parentFolder" => "상위 폴더를 재생목록으로",
        "control.subtitles.up" => "자막 · 위로 이동",
        "control.subtitles.down" => "자막 · 아래로 이동",
        "control.subtitles.larger" => "자막 · 글자 크게",
        "control.subtitles.smaller" => "자막 · 글자 작게",
        "control.navigation.previous" => "이전 항목",
        "control.navigation.next" => "다음 항목",
        "control.navigation.previousPage" => "이전 항목 · 크게 이동",
        "control.navigation.nextPage" => "다음 항목 · 크게 이동",
        "control.queue.autoAdvance" => "자동 다음 항목",
        "control.playbackBar.pin" => "재생 바 고정 / 해제",
        "control.queue.search" => "재생목록 검색",
        null or "" => "사용자 동작",
        var name => FlyleafPluginOptionDescriptions.Label(name.StartsWith("app.", StringComparison.Ordinal) ? name[4..] : name).Replace('_', ' ').Replace('.', ' ')
    };
    static TextBox CaptureField(Func<FlyleafShortcutGesture, string?> assign, Func<FlyleafShortcutGesture?> get, TextBlock error)
    {
        var field = new TextBox { Width = 128, IsReadOnly = true, Tag = "FlyleafKeyCapture", Text = get()?.ToString() ?? "단축키 입력…", ToolTip = "선택한 뒤 단축키를 누르세요. Tab은 포커스 이동, Escape는 취소" };
        field.SetResourceReference(StyleProperty, "FlyleafME.InputStyle");
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { field.Text = get()?.ToString() ?? "단축키 입력…"; field.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); return; }
            if (e.IsRepeat) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.LWin or Key.RWin or Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return;
            var modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Windows) != 0) { error.Text = "Windows 키 조합은 지원하지 않습니다."; return; }
            var gesture = new FlyleafShortcutGesture(key, modifiers.HasFlag(ModifierKeys.Alt), modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift), get()?.IsKeyUp ?? false);
            string? message = assign(gesture); error.Text = message ?? "";
            field.Text = get()?.ToString() ?? "단축키 입력…";
        };
        return field;
    }
}
