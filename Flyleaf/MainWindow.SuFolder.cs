using System.IO;

using Flyleaf.Controls.WPF;
using FlyleafLib;

namespace Flyleaf;

// Su플레이어: 파일 하나를 열면 그 파일이 있는 폴더가 재생목록이 되고,
// Backspace(상위 폴더)를 누르면 한 단계 위 폴더가 재생목록이 됨 (보던 영상은 끊지 않음)
public partial class MainWindow
{
    string? suFolder;

    static bool IsSuLocalMediaFile(string input)
    {
        if (IsPlaylistInput(input) || Utils.ExtensionsSubtitles.Contains(Utils.GetUrlExtention(input))) return false;
        try { return Path.IsPathFullyQualified(input) && File.Exists(input); }
        catch (ArgumentException) { return false; }
    }

    static FolderImportOptions SuFolderOptions(string? file)
    {
        // 음악을 열었으면 음악만, 그 밖에는 영상만 (하위 폴더 포함, 최신순: 폴더 열기와 같은 규칙)
        bool audio = file != null && Utils.ExtensionsAudio.Contains(Utils.GetUrlExtention(file)) && !Utils.ExtensionsVideo.Contains(Utils.GetUrlExtention(file));
        return new(audio ? FolderMediaType.Audio : FolderMediaType.Video, IncludeSubfolders: true, FolderSort.ModifiedNewest);
    }

    static bool IsInsideFolder(string path, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return (Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    static string SuFolderTitle(string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return string.IsNullOrEmpty(name) ? folder : name;
    }

    async Task<string[]> ScanSuFolder(string folder, string? file)
    {
        playlistStage = "Scanning folder for media";
        var scans = await FolderQueueImport.ScanAsync([folder], SuFolderOptions(file), playlistLifetime.Token);
        return scans.TryGetValue(folder, out var result) ? result.Paths : [];
    }

    /// <summary>파일을 열면 재생목록은 항상 보이게</summary>
    void ShowSuPlaylist()
    {
        if (playlistDisposed || !MediaElement.IsLoaded || MediaElement.HasOverlayPanel) return;
        try { MediaElement.ShowPanel("queue"); }
        catch (InvalidOperationException) { }
    }

    void MarkSuFolderPlaylist(string folder)
    {
        suFolder = folder;
        playlistPath = null; playlistName = SuFolderTitle(folder);
        savedQueueRevision = MediaElement.Queue.Revision;
        UpdatePlaylistStatus();
    }

    async Task OpenSuFolderOfFile(string file)
    {
        var folder = Path.GetDirectoryName(file);
        if (folder == null) { await OpenQueueInputs([file]); return; }
        if (!await ConfirmPlaylistReplacement() || playlistDisposed) return;

        string[] paths;
        try { paths = await ScanSuFolder(folder, file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { paths = []; }
        if (playlistDisposed) return;
        if (!paths.Contains(file, StringComparer.OrdinalIgnoreCase)) paths = [file, .. paths];

        MediaElement.Albums.ReturnToLive(); // Su: 앨범을 덮어쓰지 않게
        MediaElement.Queue.ApplyEntries(paths.Select(path => new FlyleafQueueEntry { Input = path }));
        MarkSuFolderPlaylist(folder);
        var target = MediaElement.Queue.Sources.FirstOrDefault(source => string.Equals(source.Input, file, StringComparison.OrdinalIgnoreCase))
            ?? MediaElement.Queue.Sources.FirstOrDefault();
        if (target != null) MediaElement.Queue.Open(target, play: Player.Config.Playback.AutoPlay);
        ShowSuPlaylist();
    }

    async void GoToParentFolder()
    {
        if (playlistDisposed) return;
        await RunPlaylistOperation(GoToParentFolderCore);
    }

    async Task GoToParentFolderCore()
    {
        {
            var current = MediaElement.Queue.CurrentSource?.Input ?? Player.Playlist.Url;
            var currentFile = current != null && IsSuLocalMediaFile(current) ? current : null;
            // 지금 목록이 폴더 목록이고 보던 파일이 그 안에 있으면 그 폴더 기준, 아니면 보던 파일의 폴더 기준
            var fileFolder = currentFile != null ? Path.GetDirectoryName(currentFile) : null;
            var baseFolder = suFolder != null && (fileFolder == null || IsInsideFolder(fileFolder, suFolder)) ? suFolder : fileFolder;
            if (baseFolder == null) { MediaElement.ShowOSD("상위 폴더를 알 수 없습니다 (로컬 파일을 열어 주세요)"); return; }
            var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(baseFolder))?.FullName;
            if (parent == null) { MediaElement.ShowOSD("더 위 폴더가 없습니다"); return; }
            if (!await ConfirmPlaylistReplacement() || playlistDisposed) return;

            MediaElement.ShowOSD($"상위 폴더 읽는 중: {SuFolderTitle(parent)}");
            var paths = await ScanSuFolder(parent, currentFile);
            if (playlistDisposed) return;
            if (paths.Length == 0) { MediaElement.ShowOSD($"상위 폴더에 미디어가 없습니다: {SuFolderTitle(parent)}"); return; }

            MediaElement.Albums.ReturnToLive();
            // 보던 영상은 멈추지 않고 목록만 바꿈 (새 목록에 있으면 그 항목이 현재 항목으로 이어짐)
            MediaElement.Queue.ReplaceEntries(paths.Select(path => new FlyleafQueueEntry { Input = path }));
            MarkSuFolderPlaylist(parent);
            MediaElement.ShowOSD($"상위 폴더: {SuFolderTitle(parent)} · {paths.Length:N0}개");
        }
    }
}
