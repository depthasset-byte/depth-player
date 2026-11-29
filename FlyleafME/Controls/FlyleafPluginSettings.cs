using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FlyleafLib.MediaPlayer;
using FlyleafLib.Plugins;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;
/// <summary>Installed plugin options with optional application-supplied presentation metadata.</summary>
public sealed class FlyleafPluginSettings : FlyleafSettingsEditor
{
    /// <summary>Override a plugin option's presentation; return null to use built-in/type-derived metadata.</summary>
    public Func<string, string, FlyleafPluginOptionDescription?>? DescribeOption { get; set; }
    string? selectedPlugin;
    readonly Button pluginSelector = Button("");
    readonly Dictionary<string, StackPanel> pluginBodies = new(StringComparer.Ordinal);
    ContextMenu? pluginMenu;
    public FlyleafPluginSettings()
    {
        pluginSelector.HorizontalAlignment = HorizontalAlignment.Left;
        pluginSelector.Margin = new Thickness(0, 12, 0, 6);
        pluginSelector.Click += (_, _) =>
        {
            if (pluginMenu != null) pluginMenu.IsOpen = false;
            var menu = new ContextMenu { PlacementTarget = pluginSelector, Placement = PlacementMode.Bottom };
            menu.SetResourceReference(StyleProperty, "FlyleafME.ThemeContextMenuStyle");
            foreach (var name in pluginBodies.Keys)
            {
                var item = new MenuItem { Header = PluginTitle(name), IsCheckable = true, IsChecked = name == selectedPlugin };
                item.Click += (_, _) => SelectPlugin(name);
                menu.Items.Add(item);
            }
            pluginMenu = menu; menu.IsOpen = true;
        };
        Unloaded += (_, _) => { if (pluginMenu != null) pluginMenu.IsOpen = false; pluginMenu = null; };
    }
    static string PluginTitle(string name) => name == "BitSwarmPlugin" ? "BitSwarm" : name;
    void SelectPlugin(string name)
    {
        selectedPlugin = name;
        if (Context?.UIConfig is { } uiConfig) uiConfig.SelectedPlugin = name;
        ShowSelectedPlugin();
    }
    void ShowSelectedPlugin()
    {
        pluginSelector.Content = PluginTitle(selectedPlugin ?? "플러그인") + " ▾";
        foreach (var (name, body) in pluginBodies) body.Visibility = name == selectedPlugin ? Visibility.Visible : Visibility.Collapsed;
    }
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config;
    protected override void Build()
    {
        BeginPage("플러그인");
        if (pluginMenu != null) pluginMenu.IsOpen = false;
        pluginMenu = null; pluginBodies.Clear();
        if (player == null) return;
        var configured = player.Config.Plugins;
        var installed = Engine.Plugins.Types.Values.Where(t => configured.TryGetValue(t.Name, out var options) && options.Count > 0).OrderBy(t => t.Name).ToArray();
        if (installed.Length == 0)
        {
            Children.Add(Text("설정할 수 있는 외부 플러그인이 로드되지 않았습니다. 플러그인은 프로그램 시작 시 검색되므로, 플러그인을 설치하거나 업데이트한 뒤에는 다시 시작하세요.", true));
            return;
        }
        Children.Add(Text("변경 사항은 이후 플러그인 작업부터 적용되며, 일부 플러그인은 즉시 적용합니다. 편집해도 진행 중인 추출을 다시 시작하거나 미디어를 다시 열지 않습니다.", true));
        var remembered = Context?.UIConfig is { } uiConfig ? uiConfig.SelectedPlugin : selectedPlugin;
        selectedPlugin = installed.FirstOrDefault(t => t.Name == remembered)?.Name ?? installed[0].Name;
        Children.Add(pluginSelector);
        foreach (var pluginType in installed)
        {
            var pluginBody = new StackPanel(); pluginBodies.Add(pluginType.Name, pluginBody); Children.Add(pluginBody);
            FlyleafSettingsSearch.Section(pluginBody, PluginTitle(pluginType.Name), () => SelectPlugin(pluginType.Name));
            var values = configured[pluginType.Name];
            Observe(values);
            Dictionary<string, string> defaults;
            try
            {
                using var instance = PluginHandler.CreatePluginInstance(pluginType);
                defaults = new(instance.GetDefaultOptions(), StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                var fallback = Group(pluginType.Name, null, pluginBody);
                fallback.Children.Add(Text("옵션 설명을 불러올 수 없습니다: " + ex.Message, true));
                Options(fallback, () => new(values), v => UpdateUnknown(values, v, []), "플러그인 옵션 · 이름 / 값");
                continue;
            }
            var pluginTitle = PluginTitle(pluginType.Name);
            pluginBody.Children.Add(Text($"버전 {pluginType.Version}", true));
            var declared = pluginType.Type.GetNestedTypes(BindingFlags.Public)
                .Where(t => t.Name.EndsWith("Options", StringComparison.Ordinal))
                .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().PropertyType, StringComparer.Ordinal);
            var descriptions = defaults.Select(pair => (pair.Key, Default: pair.Value,
                Info: DescribeOption?.Invoke(pluginType.Name, pair.Key) ?? FlyleafPluginOptionDescriptions.Describe(pluginType.Name, pair.Key, pair.Value, declared.GetValueOrDefault(pair.Key)))).ToArray();
            var advanced = new StackPanel();
            foreach (var group in descriptions.GroupBy(d => d.Info.Group))
            {
                var entries = group.ToArray();
                var section = Group(group.Key, () =>
                {
                    var reset = FlyleafSettingsReset.GetDefaults(this).Plugins;
                    var source = reset.TryGetValue(pluginType.Name, out var options) ? options : null;
                    foreach (var option in entries) values[option.Key] = source?.GetValueOrDefault(option.Key) ?? option.Default;
                }, group.Key == "고급" ? advanced : pluginBody);
                foreach (var option in entries)
                {
                    string Read() => values.GetValueOrDefault(option.Key) ?? option.Default;
                    void Write(string value) => values[option.Key] = value;
                    var info = option.Info;
                    string? invalid = null;
                    if (info.Kind == FlyleafPluginOptionKind.Boolean && !bool.TryParse(Read(), out _)) invalid = "저장된 값이 true/false가 아닙니다.";
                    bool ValidInteger(string text) => FlyleafSettingsValues.TryInteger(text, info.Minimum, info.Maximum, out var v) && (info.MultipleOf <= 1 || v % info.MultipleOf == 0);
                    if (info.Kind == FlyleafPluginOptionKind.Integer && !ValidInteger(Read())) invalid = "저장된 값이 허용 범위나 증가 단위를 벗어났습니다.";
                    if (invalid != null)
                    {
                        TextEntry(section, info.Label, Read, Write, v => info.Kind == FlyleafPluginOptionKind.Boolean
                            ? bool.TryParse(v, out _) ? null : "true 또는 false를 입력하세요."
                            : ValidInteger(v) ? null : $"{info.Minimum}에서 {info.Maximum} 사이의 정수" + (info.MultipleOf > 1 ? $"({info.MultipleOf}의 배수)를 입력하세요." : "를 입력하세요."));
                        section.Children.Add(Text(invalid + " 값을 고치거나 이 그룹을 초기화하세요.", true));
                    }
                    else switch (info.Kind)
                    {
                        case FlyleafPluginOptionKind.Boolean:
                            Toggle(section, info.Label, info.Help, () => bool.TryParse(Read(), out var v) && v, v => Write(v ? "true" : "false")); break;
                        case FlyleafPluginOptionKind.Integer:
                            Number(section, info.Label, info.Unit, () => long.TryParse(Read(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0,
                                v => Write(((long)v).ToString(CultureInfo.InvariantCulture)), info.Minimum, info.Maximum,
                                v => v != Math.Truncate(v) ? "정수를 입력하세요." : info.MultipleOf > 1 && v % info.MultipleOf != 0 ? $"{info.MultipleOf}의 배수를 입력하세요." : null); break;
                        case FlyleafPluginOptionKind.Choice when info.Choices is { Length: > 0 } choices:
                            Choice(section, info.Label, Read, Write, choices.Select(c => (c, c switch { "Auto" => "자동", "Normal" => "일반", "Private" => "비공개", _ => c })).ToArray()); break;
                        case FlyleafPluginOptionKind.Folder:
                            Folder(section, info.Label, Read, Write, allowRelative: true); break;
                        case FlyleafPluginOptionKind.File:
                            FilePath(section, info.Label, Read, Write); break;
                        default:
                            TextEntry(section, info.Label, Read, Write, trim: false); break;
                    }
                    if (info.Kind != FlyleafPluginOptionKind.Boolean && info.Help.Length > 0) section.Children.Add(Text(info.Help, true));
                }
            }
            var extra = Group("추가 옵션", null, advanced);
            Options(extra, () => values.Where(p => !defaults.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value),
                v => UpdateUnknown(values, v, defaults.Keys.ToHashSet(StringComparer.Ordinal)), "인식되지 않은 옵션 · 이름 / 값");
            var expander = new Expander { Header = Text(pluginTitle + " · 고급"), Content = advanced, Margin = new Thickness(0, 18, 0, 0) };
            FlyleafSettingsSearch.Section(expander, "고급");
            expander.SetResourceReference(Control.ForegroundProperty, "FlyleafME.TextBrush"); pluginBody.Children.Add(expander);
        }
        ShowSelectedPlugin();
        Refresh();
    }
    static void UpdateUnknown(Utils.ObservableDictionary<string, string> values, Dictionary<string, string> replacement, HashSet<string> known)
    {
        if (replacement.Keys.Any(known.Contains)) throw new ArgumentException("알려진 플러그인 옵션은 위의 전용 항목에서 편집하세요.");
        foreach (var key in values.Keys.Where(k => !known.Contains(k) && !replacement.ContainsKey(k)).ToArray()) values.Remove(key);
        foreach (var pair in replacement) values[pair.Key] = pair.Value;
    }
}
