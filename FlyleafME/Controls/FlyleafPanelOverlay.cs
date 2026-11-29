using System.IO;
using System.Text.Json;

namespace Flyleaf.Controls.WPF;

/// <summary>Su플레이어: 영상 위에 뜨는 패널(재생목록) 배경의 불투명도. 앨범 파일과 같은 폴더의 SuPlayer.Panel.json에 저장됩니다.</summary>
public static class FlyleafPanelOverlay
{
    sealed class Stored { public double BackgroundOpacity { get; set; } = DefaultOpacity; }

    public const double DefaultOpacity = 0.6;
    const double Minimum = 0, Maximum = 1;
    static double? opacity;

    public static event EventHandler? Changed;

    static string StorePath => Path.Combine(Path.GetDirectoryName(FlyleafAlbums.StorePath)!, "SuPlayer.Panel.json");

    /// <summary>0 = 완전 투명, 1 = 불투명</summary>
    public static double BackgroundOpacity
    {
        get => opacity ??= Load();
        set
        {
            value = Math.Clamp(value, Minimum, Maximum);
            if (opacity is { } current && Math.Abs(current - value) < 0.001) return;
            opacity = value;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    static double Load()
    {
        try
        {
            if (File.Exists(StorePath) && JsonSerializer.Deserialize<Stored>(File.ReadAllText(StorePath)) is { } stored)
                return Math.Clamp(stored.BackgroundOpacity, Minimum, Maximum);
        }
        catch { }
        return DefaultOpacity;
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(new Stored { BackgroundOpacity = BackgroundOpacity }));
        }
        catch { }
    }
}
