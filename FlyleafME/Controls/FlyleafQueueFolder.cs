using System.Windows;

namespace Flyleaf.Controls.WPF;

/// <summary>Su플레이어 재생목록의 폴더 줄 (탐색기처럼 하위 폴더를 폴더로 보여 줌). 화면 표시용이며 재생 순서는 그대로입니다.</summary>
public sealed class FlyleafQueueFolder : NotifyPropertyChanged
{
    Thickness indent;
    bool expanded = true;
    int count;

    public string FullPath { get; }
    public string Name { get; }
    public Thickness Indent => indent;
    public bool IsExpanded => expanded;
    public string Chevron => expanded ? "⌄" : "›";
    public string CountText => $"{count}개";
    public bool IsCurrent => false;
    public FlyleafQueueSource[] Sources { get; private set; } = [];

    internal FlyleafQueueFolder(string fullPath, string name) { FullPath = fullPath; Name = name; }

    internal void Update(int depth, int files, bool isExpanded, List<FlyleafQueueSource> sources)
    {
        Sources = [.. sources];
        Set(ref indent, new Thickness(depth * 16, 0, 0, 0), propertyName: nameof(Indent));
        if (Set(ref expanded, isExpanded, propertyName: nameof(IsExpanded))) Raise(nameof(Chevron));
        if (Set(ref count, files, propertyName: nameof(CountText))) { }
    }
}
