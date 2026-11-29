using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FlyleafLib;
using Flyleaf.Controls.WPF;

namespace Flyleaf;

// Application content: no dependency on the reusable panel's visual tree or placement.
internal static class ReviewNotesPanel
{
    sealed class NotesModel : NotifyPropertyChanged
    {
        string notes = "오프닝 장면 검토하기.";
        public string Notes { get => notes; set => Set(ref notes, value); }
    }

    internal static FrameworkElement Create(FlyleafPanelContext context)
    {
        var content = new StackPanel { DataContext = new NotesModel() };
        var label = new TextBlock { Text = "프로그램 메모", Margin = new Thickness(0, 0, 0, 12) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "FlyleafME.TextBrush");
        content.Children.Add(label);
        var source = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        source.SetResourceReference(TextBlock.ForegroundProperty, "FlyleafME.TextBrush");
        source.SetBinding(TextBlock.TextProperty, new Binding("Player.Playlist.Selected.Title")
        { Source = context, TargetNullValue = "열린 미디어 없음", StringFormat = "원본: {0}" });
        content.Children.Add(source);
        var notes = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140 };
        notes.SetBinding(TextBox.TextProperty, new Binding(nameof(NotesModel.Notes))
        { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        content.Children.Add(notes);
        var hint = new TextBlock
        {
            Text = "이 패널은 왼쪽 도킹과 띄우기만 할 수 있습니다. 옮기거나 닫아도 메모는 메모리에 남아 있습니다.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "FlyleafME.SecondaryTextBrush");
        content.Children.Add(hint);
        var close = new Button { Content = "패널 닫기", HorizontalAlignment = HorizontalAlignment.Left };
        close.Click += (_, _) => context.Close();
        content.Children.Add(close);
        return content;
    }
}
