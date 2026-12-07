using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace Flyleaf.Controls.WPF;

/// <summary>Su플레이어 앨범 하나 (팟플레이어의 재생목록 탭). IsLive인 것은 화면에 없는 임시 목록입니다.</summary>
public sealed class FlyleafAlbum : NotifyPropertyChanged
{
    string name;
    bool isSelected;
    public string Name { get => name; set => Set(ref name, value); }
    public bool IsLive { get; }
    public bool IsSelected { get => isSelected; internal set => Set(ref isSelected, value); }
    internal List<FlyleafQueueEntry> Entries { get; set; } = [];
    internal FlyleafAlbum(string name, bool isLive = false) { this.name = name; IsLive = isLive; }
}

/// <summary>
/// Su플레이어 앨범 관리: 탭을 바꾸면 재생은 그대로 두고 재생목록 내용만 그 앨범으로 바꿉니다.
/// 앨범(첫 탭 제외)은 설정 폴더의 SuPlayer.Albums.json에 저장됩니다.
/// </summary>
public sealed class FlyleafAlbums : NotifyPropertyChanged
{
    /// <summary>앱이 시작할 때 설정 폴더 기준으로 지정합니다.</summary>
    public static string StorePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DepthPlayer", "DepthPlayer.Albums.json");

    sealed class StoredEntry { public string Input { get; set; } = ""; public string? Title { get; set; } public string? UserAgent { get; set; } public string? Referrer { get; set; } }
    sealed class StoredAlbum { public string Name { get; set; } = ""; public List<StoredEntry> Entries { get; set; } = []; }
    sealed class Store { public List<StoredAlbum> Albums { get; set; } = []; }

    static readonly JsonSerializerOptions json = new() { WriteIndented = true };

    readonly FlyleafQueue queue;
    readonly FlyleafAlbum live = new("재생목록", isLive: true);
    readonly DispatcherTimer saveTimer;
    List<FlyleafQueueEntry> liveEntries = [];
    FlyleafAlbum selected;
    bool switching;

    public ObservableCollection<FlyleafAlbum> Albums { get; } = [];
    public FlyleafAlbum Selected => selected;
    public string? LastError { get; private set; }

    internal FlyleafAlbums(FlyleafQueue queue)
    {
        this.queue = queue;
        // Su: 고정 "재생목록" 탭은 화면에 두지 않음. 어떤 앨범도 고르지 않은 상태 = 임시 목록(저장 안 됨).
        selected = live;
        foreach (var album in Load()) Albums.Add(album);
        saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        queue.PropertyChanged += (_, e) =>
        {
            if (switching || e.PropertyName != nameof(FlyleafQueue.Revision) || selected.IsLive) return;
            selected.Entries = queue.CaptureEntries().ToList(); // 앨범 탭에서 고친 내용은 바로 그 앨범에 저장
            saveTimer.Stop(); saveTimer.Start();
        };
    }

    public void Select(FlyleafAlbum album)
    {
        if (ReferenceEquals(album, selected) || (!Albums.Contains(album) && !ReferenceEquals(album, live))) return;
        var current = queue.CaptureEntries().ToList();
        if (selected.IsLive) liveEntries = current; else { selected.Entries = current; Save(); }
        selected.IsSelected = false;
        selected = album; album.IsSelected = true;
        switching = true;
        try { queue.ReplaceEntries(album.IsLive ? liveEntries : album.Entries); }
        finally { switching = false; }
        Raise(nameof(Selected));
    }

    /// <summary>파일을 새로 "열기"할 때는 앨범을 덮어쓰지 않도록 임시 목록(앨범 선택 없음)으로 먼저 돌아갑니다.</summary>
    public void ReturnToLive() => Select(live);

    public FlyleafAlbum Add(string name)
    {
        var album = new FlyleafAlbum(UniqueName(name));
        Albums.Add(album); Save(); Select(album);
        return album;
    }

    public void Rename(FlyleafAlbum album, string name)
    {
        if (album.IsLive || string.IsNullOrWhiteSpace(name)) return;
        album.Name = name.Trim(); Save();
    }

    public void Delete(FlyleafAlbum album)
    {
        if (album.IsLive || !Albums.Contains(album)) return;
        if (ReferenceEquals(album, selected)) Select(live);
        Albums.Remove(album); Save();
    }

    string UniqueName(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "새 앨범" : name.Trim();
        var candidate = name;
        for (int i = 2; Albums.Any(a => string.Equals(a.Name, candidate, StringComparison.CurrentCultureIgnoreCase)); i++) candidate = $"{name} {i}";
        return candidate;
    }

    static IEnumerable<FlyleafAlbum> Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return [];
            var store = JsonSerializer.Deserialize<Store>(File.ReadAllText(StorePath)) ?? new();
            return store.Albums.Where(a => !string.IsNullOrWhiteSpace(a.Name)).Select(a => new FlyleafAlbum(a.Name)
            {
                Entries = a.Entries.Where(e => !string.IsNullOrWhiteSpace(e.Input))
                    .Select(e => new FlyleafQueueEntry { Input = e.Input, Title = e.Title, UserAgent = e.UserAgent, Referrer = e.Referrer }).ToList()
            }).ToList();
        }
        catch { return []; }
    }

    void Save()
    {
        try
        {
            var store = new Store
            {
                Albums = Albums.Where(a => !a.IsLive).Select(a => new StoredAlbum
                {
                    Name = a.Name,
                    Entries = a.Entries.Select(e => new StoredEntry { Input = e.Input, Title = e.Title, UserAgent = e.UserAgent, Referrer = e.Referrer }).ToList()
                }).ToList()
            };
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var temp = StorePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(store, json));
            File.Move(temp, StorePath, overwrite: true);
            LastError = null;
        }
        catch (Exception ex) { LastError = ex.Message; }
    }
}
