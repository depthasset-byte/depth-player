using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

using Flyleaf.Controls.WPF;

namespace Flyleaf;

internal sealed class FolderImportDialog : FlyleafModalDialog
{
    readonly (FolderMediaType Type, CheckBox Box)[] media =
    [
        (FolderMediaType.Audio, MediaCheck("오디오")),
        (FolderMediaType.Video, MediaCheck("영상")),
        (FolderMediaType.Images, MediaCheck("이미지")),
        (FolderMediaType.Animations, MediaCheck("애니메이션"))
    ];
    readonly CheckBox allMedia = MediaCheck("모든 미디어");
    readonly ComboBox sort;
    readonly CheckBox subfolders = new() { Content = "하위 폴더 포함", IsChecked = true, Margin = new Thickness(0, 12, 0, 12) };
    readonly Button confirm = new() { IsDefault = true };
    bool settingAllMedia;

    FolderMediaType SelectedMedia
    {
        get
        {
            var selected = FolderMediaType.None;
            foreach (var (type, box) in media)
                if (box.IsChecked == true) selected |= type;
            return selected;
        }
    }

    internal FolderImportOptions Options => new(SelectedMedia, subfolders.IsChecked == true, (FolderSort)sort.SelectedIndex);

    internal FolderImportDialog(ResourceDictionary theme, IReadOnlyList<string> folders, bool append)
        : base(append ? (folders.Count == 1 ? "재생목록에 폴더 추가" : "재생목록에 폴더 추가")
            : (folders.Count == 1 ? "폴더 열기" : "폴더 열기"))
    {
        Resources.MergedDictionaries.Add(theme);

        var body = new StackPanel { Width = 345, Margin = new Thickness(18) };
        var selection = folders.Count == 1 ? folders[0] : $"폴더 {folders.Count:N0}개 선택됨";
        body.Children.Add(new TextBlock { Text = selection, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        allMedia.FontWeight = FontWeights.SemiBold;
        allMedia.Checked += (_, _) => SetAllMedia(true);
        allMedia.Unchecked += (_, _) => SetAllMedia(false);
        body.Children.Add(allMedia);
        var types = new UniformGrid { Columns = 2, Margin = new Thickness(24, 4, 0, 14) };
        foreach (var (_, box) in media)
        {
            box.Checked += MediaTypeChanged;
            box.Unchecked += MediaTypeChanged;
            types.Children.Add(box);
        }
        body.Children.Add(types);
        sort = Selector(body, "정렬 기준", ["파일 탐색기", "이름 (A–Z)", "이름 (Z–A)", "이름 숫자순 (A–Z)", "이름 숫자순 (Z–A)",
            "수정한 날짜 (최신순)", "수정한 날짜 (오래된순)", "크기 (큰 순)", "크기 (작은 순)"]);
        var sortHelp = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed
        };
        sortHelp.SetResourceReference(ForegroundProperty, "FlyleafME.SecondaryTextBrush");
        sort.SelectionChanged += (_, _) =>
        {
            sortHelp.Text = (FolderSort)sort.SelectedIndex switch
            {
                FolderSort.NumberAscending or FolderSort.NumberDescending => "이름 전체를 비교하되 연속된 숫자는 수로 읽습니다 (2가 10보다 앞).",
                FolderSort.Explorer => "열려 있는 탐색기 폴더의 표시 순서를 따르고, 그 밖의 항목은 Windows 이름순으로 정렬합니다.",
                _ => ""
            };
            sortHelp.Visibility = sortHelp.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        sort.SelectedIndex = (int)FolderSort.ModifiedNewest; // Su: 기본은 최신 날짜순
        body.Children.Add(sortHelp);
        subfolders.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
        body.Children.Add(subfolders);

        confirm.Content = append ? "재생목록에 추가" : "열기";
        var cancel = new Button { Content = "취소", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in new[] { confirm, cancel })
        {
            button.SetResourceReference(StyleProperty, "FlyleafME.ButtonStyle");
            actions.Children.Add(button);
        }
        confirm.Click += (_, _) => DialogResult = true;
        body.Children.Add(actions);
        Body.Content = body;
    }

    static CheckBox MediaCheck(string label)
    {
        var box = new CheckBox { Content = label, IsChecked = true, MinHeight = 22 };
        box.SetResourceReference(StyleProperty, "FlyleafME.CheckBoxStyle");
        return box;
    }

    void SetAllMedia(bool isChecked)
    {
        settingAllMedia = true;
        foreach (var (_, box) in media) box.IsChecked = isChecked;
        settingAllMedia = false;
        confirm.IsEnabled = isChecked;
    }

    void MediaTypeChanged(object sender, RoutedEventArgs e)
    {
        if (settingAllMedia) return;
        var selected = SelectedMedia;
        allMedia.IsChecked = selected switch
        {
            FolderMediaType.All => true,
            FolderMediaType.None => false,
            _ => null
        };
        confirm.IsEnabled = selected != FolderMediaType.None;
    }

    static ComboBox Selector(Panel body, string label, string[] options)
    {
        body.Children.Add(new TextBlock { Text = label });
        var box = new ComboBox { ItemsSource = options, Margin = new Thickness(0, 4, 0, 10) };
        box.SetResourceReference(StyleProperty, "FlyleafME.ComboBoxStyle");
        AutomationProperties.SetName(box, label);
        body.Children.Add(box);
        return box;
    }
}
