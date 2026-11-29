using FlyleafLib.MediaPlayer;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;
public sealed class FlyleafVideoSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Video;
    protected override void Build()
    {
        BeginPage("영상");
        if (config is not Config.VideoConfig c) return;
        Config.VideoConfig Defaults() => FlyleafSettingsReset.GetDefaults(this).Video;
        var source = Group("소스 선택", () => { var defaults = Defaults(); c.MaxVerticalResolutionCustom = defaults.MaxVerticalResolutionCustom; c.ZoomOffset = defaults.ZoomOffset; });
        Integer(source, "선호 최대 높이", "픽셀 · 0 = 자동", () => c.MaxVerticalResolutionCustom, v => c.MaxVerticalResolutionCustom = v, 0, 16384);
        source.Children.Add(Text("이후 소스 선택 시 소스 선택 플러그인이 사용합니다. 현재 영상 스트림의 크기를 바꾸거나 전환하지 않습니다.", true));
        Integer(source, "확대/축소 간격", "%", () => c.ZoomOffset, v => c.ZoomOffset = v, 1, 100);
        var display = Group("출력", () =>
        {
            var defaults = Defaults();
            c.VSync = defaults.VSync; c.MaxOutputFps = defaults.MaxOutputFps; c.ClearScreen = defaults.ClearScreen;
            c.BackColor = defaults.BackColor; c.AllowHDRSwapchain = defaults.AllowHDRSwapchain; c.SuperResolution = defaults.SuperResolution; c.DoubleRate = defaults.DoubleRate;
        }, background: true);
        Toggle(display, "수직 동기화 (VSync)", "이후 프레임 출력부터 적용됩니다.", () => c.VSync != 0, v => c.VSync = v ? 1u : 0u);
        Number(display, "최대 출력 프레임 레이트", "fps", () => c.MaxOutputFps, v => c.MaxOutputFps = v, 1, 1000);
        display.Children.Add(Text("특히 빠른 재생 속도에서 렌더링 프레임 수를 제한합니다. 재생 타이밍이 바뀌면 디코더가 프레임 건너뛰기 정책을 다시 계산합니다.", true));
        Toggle(display, "열기·정지·닫기 시 화면 지우기", "이후 화면 지우기 동작부터 적용됩니다.", () => c.ClearScreen, v => c.ClearScreen = v);
        ColorEntry(display, "영상 배경색", () => c.BackColor, v => c.BackColor = v);
        Toggle(display, "HDR 출력 허용", "스왑체인을 즉시 다시 구성합니다. HDR 출력에는 현재 디스플레이에서 Windows HDR이 켜져 있어야 하며, 그렇지 않으면 SDR로 출력합니다.", () => c.AllowHDRSwapchain, v => c.AllowHDRSwapchain = v, background: true);
        Toggle(display, "슈퍼 해상도", "GPU와 D3D11 영상 프로세서가 지원하면 현재 화면에 바로 적용됩니다.", () => c.SuperResolution, v => c.SuperResolution = v, background: true);
        Toggle(display, "디인터레이스 필드 모두 출력", "지원되는 디인터레이스에서 두 배 프레임 레이트로 출력합니다. 현재 디인터레이스 방식은 영상 조정에서 설정합니다.", () => c.DoubleRate, v => c.DoubleRate = v);
        var advanced = Advanced();
        var device = Group("그래픽 장치 및 출력 표면", () => { var defaults = Defaults(); c.GPUAdapter = defaults.GPUAdapter; c.SwapChainFormat = defaults.SwapChainFormat; }, advanced);
        var adapters = new List<(string, string)> { ("", "자동 선택") };
        adapters.AddRange(Engine.Video.GPUAdapters.Values.Select(a => (a.Description, a.Description)));
        Choice(device, "그래픽 어댑터", () => c.GPUAdapter ?? "", v => c.GPUAdapter = v, adapters.Distinct().ToArray());
        device.Children.Add(Text("어댑터 설정은 렌더러를 다음에 만들 때 적용되며, 현재 재생을 다른 GPU로 옮기지 않습니다.", true));
        Choice(device, "SDR 스왑체인 형식", () => c.SwapChainFormat, v => c.SwapChainFormat = v,
            Enum.GetValues<SwapChainFormat>().Select(v => (v, v.ToString())).ToArray());
        device.Children.Add(Text("다음 스왑체인 생성 시 적용됩니다. HDR 출력 중에는 자체 부동소수점 형식을 쓸 수 있습니다.", true));
        var decoder = Group("디코더", () =>
        {
            var defaults = Defaults();
            c.HWAcceleration = defaults.HWAcceleration; c.DecoderThreads = defaults.DecoderThreads;
            c.AllowProfileMismatch = defaults.AllowProfileMismatch; c.ShowCorrupted = defaults.ShowCorrupted;
            c.LowDelay = defaults.LowDelay; c.AllowDropFrames = defaults.AllowDropFrames;
            c.MaxErrors = defaults.MaxErrors; c.Codec = defaults.Codec; c.CodecOpt = new(defaults.CodecOpt);
            c.MaxFrames = defaults.MaxFrames;
        }, advanced, background: true);
        decoder.Children.Add(Text("디코더 선택, 스레드, 코덱 플래그는 다음에 영상 디코더를 열 때 적용됩니다. 오류 제한은 디코더가 다음에 실행될 때 읽힙니다. 편집해도 미디어를 다시 열지 않습니다.", true));
        Toggle(decoder, "하드웨어 디코딩", "코덱과 장치가 지원하면 하드웨어 가속 디코딩을 사용합니다.", () => c.HWAcceleration, v => c.HWAcceleration = v);
        Integer(decoder, "디코딩 프레임 대기열", "프레임", () => c.MaxFrames, v => c.MaxFrames = v, 1, 64, background: true);
        decoder.Children.Add(Text("대기열 크기를 바꾸면 영상 프레임을 다시 할당하고 재생을 재동기화합니다. GPU 제한 때문에 실제 크기가 줄어들 수 있습니다.", true));
        Integer(decoder, "디코더 스레드 수", "0 = 코덱 기본값", () => c.DecoderThreads, v => c.DecoderThreads = v, 0, 256);
        Toggle(decoder, "하드웨어 프로파일 불일치 허용", "코덱 프로파일이 장치가 보고한 지원 범위와 달라도 가속을 사용합니다.", () => c.AllowProfileMismatch, v => c.AllowProfileMismatch = v);
        Toggle(decoder, "손상된 프레임 허용", "디코더가 손상으로 표시한 프레임도 출력합니다.", () => c.ShowCorrupted, v => c.ShowCorrupted = v);
        Toggle(decoder, "저지연 디코딩", "재생 설정의 지연 옵션으로도 바뀝니다. 저장된 디코더 설정일 뿐, 현재 스트림의 지연 측정값은 아닙니다.", () => c.LowDelay, v => c.LowDelay = v);
        Toggle(decoder, "디코더 프레임 버리기 허용", "디코더의 프레임 건너뛰기 정책과 저지연 플래그를 제어합니다.", () => c.AllowDropFrames, v => c.AllowDropFrames = v);
        Integer(decoder, "최대 디코딩 오류 수", "개", () => c.MaxErrors, v => c.MaxErrors = v, 1, 100000);
        TextEntry(decoder, "디코더 지정 · 비워 두면 자동 선택", () => c.Codec ?? "", v => c.Codec = v,
            v => v.Any(char.IsWhiteSpace) ? "공백 없는 디코더 이름을 입력하거나 비워 두세요." : null);
        Options(decoder, () => c.CodecOpt, v => c.CodecOpt = v);
        Refresh();
    }
}
