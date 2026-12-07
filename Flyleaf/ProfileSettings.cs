using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FlyleafLib;
using Flyleaf.Controls.WPF;
using FlyleafLib.MediaPlayer;

namespace Flyleaf;

internal sealed class ProfileSettings : FlyleafSettingsEditor
{
    readonly MainWindow owner;

    public ProfileSettings(MainWindow owner)
    {
        this.owner = owner;
        Loaded += (_, _) => App.Instance.Profiles.MetadataChanged += ProfilesChanged;
        Unloaded += (_, _) => App.Instance.Profiles.MetadataChanged -= ProfilesChanged;
    }

    void ProfilesChanged(object? sender, EventArgs e) => Refresh();

    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config;

    protected override void Build()
    {
        BeginPage("프로필", "변경 사항은 뎁스플레이어를 종료할 때 저장됩니다.");
        var profiles = App.Instance.Profiles;
        var session = owner.Profile;
        var group = Group("사용 중인 프로필", null);
        var selector = Selector("사용 중인 프로필");
        group.Children.Add(selector);
        var create = MakeButton("만들기…");
        create.ToolTip = "출고 기본값으로 프로필 만들기";
        var copy = MakeButton("복사…");
        copy.ToolTip = "사용 중인 프로필 복사";
        var rename = MakeButton("이름 바꾸기…");
        group.Children.Add(Actions(create, copy, rename));

        var resetGroup = Group("프로필 설정 초기화", null);
        var resetSource = Selector("초기화 기준");
        resetGroup.Children.Add(resetSource);
        var resetControl = MakeButton("미디어 컨트롤 초기화");
        var resetPlayer = MakeButton("플레이어 초기화");
        resetGroup.Children.Add(Actions(resetControl, resetPlayer));

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "FlyleafME.SecondaryTextBrush");
        group.Children.Add(status);

        bool refreshing = false;
        string? error = null;
        void Display()
        {
            refreshing = true;
            try
            {
                var choices = profiles.Current.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => (Id: (Guid?)p.Id, p.Name)).ToArray();
                DisplayChoices(selector, choices, session.Id);
                DisplayChoices(resetSource, [(null, "출고 기본값"), .. choices.Where(choice => choice.Id != session.Id)],
                    profiles.GetResetSource(session));
                status.Text = error ?? (session.PlayerSettingsPending ? "나머지 플레이어 설정을 적용하려면 새 창을 열거나 뎁스플레이어를 다시 시작하세요." : "");
                status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            finally { refreshing = false; }
        }

        void Change(Action action)
        {
            error = null;
            try
            {
                App.Instance.ActivatePlayerWindow(owner);
                action();
                owner.ApplyProfilePresentation();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Text.Json.JsonException or NotSupportedException)
            {
                error = ex.Message;
            }
            Display();
        }

        selector.SelectionChanged += (_, _) =>
        {
            if (!refreshing && selector.SelectedItem is ComboBoxItem { Tag: Guid id })
                Change(() => profiles.Select(session, id));
        };
        resetSource.SelectionChanged += (_, _) =>
        {
            if (!refreshing && resetSource.SelectedItem is ComboBoxItem item)
                Change(() => profiles.SetResetSource((Guid?)item.Tag));
        };
        create.Click += (_, _) =>
        {
            if (Context?.MediaElement?.PromptForInput("출고 기본값으로 프로필 만들기", "프로필 이름", "만들기") is { } name)
                Change(() => profiles.Create(session, name));
        };
        copy.Click += (_, _) =>
        {
            if (Context?.MediaElement?.PromptForInput("프로필 복사", "프로필 이름", "만들기") is { } name)
                Change(() => profiles.Copy(session, name));
        };
        rename.Click += (_, _) =>
        {
            if (Context?.MediaElement?.PromptForInput("프로필 이름 바꾸기", "프로필 이름", "이름 바꾸기") is { } name)
                Change(() => profiles.Rename(session, name));
        };
        resetControl.Click += (_, _) => ConfirmReset(false, "미디어 컨트롤");
        resetPlayer.Click += (_, _) => ConfirmReset(true, "플레이어");

        void ConfirmReset(bool player, string label)
        {
            if (MessageBox.Show(Window.GetWindow(this), $"이 프로필의 {label} 설정을 초기화할까요?",
                "프로필 설정 초기화", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                Change(() => profiles.Reset(session, player));
        }

        RefreshWith(Display);
        Refresh();
    }

    static void DisplayChoices(ComboBox control, (Guid? Id, string Name)[] choices, Guid? selected)
    {
        var current = control.Items.OfType<ComboBoxItem>().Select(i => ((Guid?)i.Tag, (string)i.Content));
        if (!current.SequenceEqual(choices))
        {
            control.Items.Clear();
            foreach (var (id, name) in choices) control.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        }
        control.SelectedItem = control.Items.OfType<ComboBoxItem>().Single(i => (Guid?)i.Tag == selected);
    }

    static ComboBox Selector(string name)
    {
        var selector = new ComboBox { Margin = new Thickness(0, 6, 0, 0) };
        selector.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        AutomationProperties.SetName(selector, name);
        return selector;
    }

    static WrapPanel Actions(params Button[] buttons)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var button in buttons) panel.Children.Add(button);
        return panel;
    }

    static Button MakeButton(string content)
    {
        var button = new Button { Content = content, Margin = new Thickness(0, 0, 8, 4) };
        button.SetResourceReference(StyleProperty, "FlyleafME.ButtonStyle");
        return button;
    }
}
