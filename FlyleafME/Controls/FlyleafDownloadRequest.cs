using System.IO;
using FlyleafLib.MediaFramework.MediaContext;

namespace Flyleaf.Controls.WPF;

// The final path is chosen only after the input has been resolved and streams selected.
internal sealed record FlyleafDownloadRequest(string Input, string Folder, string? Name = null, string? Extension = null,
    FlyleafDownloadSelection? Selection = null, bool AudioOnly = false, string? Title = null, bool VideoOnly = false,
    DateTimeOffset? StartAt = null, TimeSpan? RecordingDuration = null, FlyleafDownloadTarget? Target = null)
{
    internal FlyleafDownloadRequest Validate()
    {
        if (RecordingDuration is { } duration && (duration <= TimeSpan.Zero || duration > TimeSpan.FromDays(365)))
            throw new ArgumentException("녹화 길이는 0보다 크고 365일 이하여야 합니다.");
        if (StartAt is { } start && start <= DateTimeOffset.UtcNow)
            throw new ArgumentException("예약 시작 시각은 미래여야 합니다.");
        if (StartAt.HasValue && RecordingDuration.HasValue && StartAt.Value.UtcDateTime > DateTime.MaxValue - RecordingDuration.Value)
            throw new ArgumentException("녹화 종료 시각이 범위를 벗어났습니다.");
        if (AudioOnly && VideoOnly) throw new ArgumentException("오디오만 또는 영상만 중 하나만 선택하세요.");
        ArgumentException.ThrowIfNullOrWhiteSpace(Input);
        ArgumentException.ThrowIfNullOrWhiteSpace(Folder);
        if (!Path.IsPathFullyQualified(Folder)) throw new ArgumentException("다운로드 폴더의 절대 경로를 입력하세요.");
        string folder = Path.GetFullPath(Folder);
        if (File.Exists(folder)) throw new IOException("다운로드 폴더 경로가 파일입니다.");
        string? name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
        string? extension = string.IsNullOrWhiteSpace(Extension) ? null : Extension.Trim().TrimStart('.');
        if (name != null && (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || IsReserved(name) || name.Length > 200))
            throw new ArgumentException("확장자를 뺀 올바른 파일 이름을 입력하세요 (최대 200자).");
        if (extension != null && (extension.Length == 0 || extension.Length > 16 || !extension.All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("올바른 파일 확장자를 입력하거나, 비워 두어 자동으로 선택하세요.");
        return this with { Input = Input.Trim(), Folder = folder, Name = name, Extension = extension };
    }

    internal string ReserveOutput(Downloader downloader, string title, HashSet<string> reservedPaths)
    {
        string extension = Extension ?? downloader.DecCtx.Extension;
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 16 || !extension.All(char.IsAsciiLetterOrDigit))
            throw new IOException("이 입력에는 권장 출력 확장자가 없습니다. 직접 지정하세요.");
        string name = Name ?? AutomaticName(title, Input, extension);
        Directory.CreateDirectory(Folder);
        for (int i = 0; ; i++)
        {
            string path = Path.Combine(Folder, (i == 0 ? name : $"{name} ({i})") + "." + extension);
            if (reservedPaths.Contains(path))
            {
                if (Name == null) continue;
                throw new IOException("출력 파일을 다른 다운로드가 사용 중입니다.");
            }
            try { using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { } return path; }
            catch (IOException) when (Name == null && (File.Exists(path) || Directory.Exists(path))) { }
            catch (UnauthorizedAccessException) when (Name == null && Directory.Exists(path)) { }
        }
    }

    internal static string AutomaticName(string title, string input, string extension)
    {
        if (string.IsNullOrWhiteSpace(title)) title = "다운로드";
        // Local inputs often report their full filename as the title.
        if (title.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) title = title[..^(extension.Length + 1)];
        else if (File.Exists(input) && StringComparer.OrdinalIgnoreCase.Equals(title, Path.GetFileName(input))) title = Path.GetFileNameWithoutExtension(input);
        string name = Utils.GetValidFileName(title).Trim().TrimEnd('.', ' ');
        if (name.Length > 120) name = name[..(char.IsHighSurrogate(name[119]) ? 119 : 120)].TrimEnd('.', ' ');
        if (name.Length == 0) name = "다운로드";
        if (IsReserved(name)) name = "_" + name;
        return name;
    }

    static bool IsReserved(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]);
    }
}
