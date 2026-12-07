using System.IO;
using System.Text.Json;

namespace Flyleaf.Controls.WPF;

/// <summary>
/// Su플레이어: 영상 위에 뜨는 패널(재생목록)의 불투명도.
/// 배경과 버튼·입력창을 따로 조절하며, 앨범 파일과 같은 폴더의 SuPlayer.Panel.json에 저장됩니다.
/// </summary>
public static class FlyleafPanelOverlay
{
    sealed class Stored
    {
        public double BackgroundOpacity { get; set; } = DefaultOpacity;
        public double ControlsOpacity { get; set; } = DefaultControlsOpacity;
        public bool AutoHide { get; set; }
    }

    /// <summary>재생목록 자동 숨김: 켜면 평소엔 숨겨 두고 마우스가 재생목록 자리로 가면 보여 줌</summary>
    public static bool AutoHide
    {
        get => Current.AutoHide;
        set { if (Current.AutoHide == value) return; Current.AutoHide = value; Changed?.Invoke(null, EventArgs.Empty); }
    }

    public const double DefaultOpacity = 0.05, DefaultControlsOpacity = 0.05; // Su: 기본은 거의 투명 (5%)
    static Stored? stored;

    public static event EventHandler? Changed;

    static string StorePath => Path.Combine(Path.GetDirectoryName(FlyleafAlbums.StorePath)!, "DepthPlayer.Panel.json");

    static Stored Current => stored ??= Load();

    /// <summary>패널 배경. 0 = 완전 투명, 1 = 불투명</summary>
    public static double BackgroundOpacity
    {
        get => Current.BackgroundOpacity;
        set { value = Math.Clamp(value, 0, 1); if (Math.Abs(Current.BackgroundOpacity - value) < 0.001) return; Current.BackgroundOpacity = value; Changed?.Invoke(null, EventArgs.Empty); }
    }

    /// <summary>버튼·검색창·탭 같은 조작 막대의 배경. 0 = 완전 투명, 1 = 불투명</summary>
    public static double ControlsOpacity
    {
        get => Current.ControlsOpacity;
        set { value = Math.Clamp(value, 0, 1); if (Math.Abs(Current.ControlsOpacity - value) < 0.001) return; Current.ControlsOpacity = value; Changed?.Invoke(null, EventArgs.Empty); }
    }

    static Stored Load()
    {
        try
        {
            if (File.Exists(StorePath) && JsonSerializer.Deserialize<Stored>(File.ReadAllText(StorePath)) is { } value)
            {
                value.BackgroundOpacity = Math.Clamp(value.BackgroundOpacity, 0, 1);
                value.ControlsOpacity = Math.Clamp(value.ControlsOpacity, 0, 1);
                return value;
            }
        }
        catch { }
        return new Stored();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(Current));
        }
        catch { }
    }
}
