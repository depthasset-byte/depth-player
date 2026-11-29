using FlyleafLib.MediaPlayer;
using static Flyleaf.Controls.WPF.FlyleafPanelUI;

namespace Flyleaf.Controls.WPF;

public sealed class FlyleafDemuxerSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Demuxer;
    protected override void Build()
    {
        BeginPage("디먹서");
        if (config is not Config.DemuxerConfig c) return;
        Config.DemuxerConfig Defaults() => FlyleafSettingsReset.GetDefaults(this).Demuxer;
        var formats = Group("입력 형식 옵션", () => c.FormatOpt = new(Defaults().FormatOpt));
        formats.Children.Add(Text("주 입력 / 영상 디먹서입니다. 다음 형식 컨텍스트를 열 때 적용됩니다. 이름과 값은 FFmpeg 규칙을 따르며, 알 수 없는 옵션도 유지됩니다.", true));
        Options(formats, () => c.FormatOpt, v => c.FormatOpt = v, "주 입력 · 이름 / 값");
        var audio = Group("외부 오디오 형식 옵션", () => c.AudioFormatOpt = new(Defaults().AudioFormatOpt));
        Options(audio, () => c.AudioFormatOpt, v => c.AudioFormatOpt = v, "오디오 입력 · 이름 / 값");
        var subtitles = Group("외부 자막 형식 옵션", () => c.SubtitlesFormatOpt = new(Defaults().SubtitlesFormatOpt));
        Options(subtitles, () => c.SubtitlesFormatOpt, v => c.SubtitlesFormatOpt = v, "자막 입력 · 이름 / 값");
        var advanced = Advanced();
        var packets = Group("패킷 한도", () => { var defaults = Defaults(); c.BufferPackets = defaults.BufferPackets; c.MaxAudioPackets = defaults.MaxAudioPackets; }, advanced);
        Number(packets, "버퍼 패킷 한도", "0 = 제한 없음", () => c.BufferPackets, v => c.BufferPackets = (long)v, 0, int.MaxValue, Whole);
        Number(packets, "오디오 패킷 한도", "0 = 제한 없음", () => c.MaxAudioPackets, v => c.MaxAudioPackets = (long)v, 0, int.MaxValue, Whole);
        var opening = Group("입력 분석 및 강제 지정", () =>
        {
            var defaults = Defaults();
            c.AllowFindStreamInfo = defaults.AllowFindStreamInfo; c.ForceFormat = defaults.ForceFormat;
            c.ForceFPS = defaults.ForceFPS; c.IOStreamBufferSize = defaults.IOStreamBufferSize; c.FormatFlags = defaults.FormatFlags;
        }, advanced);
        Toggle(opening, "스트림 정보 분석", "다음 입력을 열 때 적용됩니다. 끄면 더 빨리 열 수 있지만 필수 스트림 정보를 얻지 못할 수 있습니다.", () => c.AllowFindStreamInfo, v => c.AllowFindStreamInfo = v);
        TextEntry(opening, "강제 형식 · 비워 두면 자동 선택", () => c.ForceFormat ?? "", v => c.ForceFormat = v);
        Number(opening, "강제 프레임 레이트", "fps · 0 = 자동", () => c.ForceFPS, v => c.ForceFPS = v, 0, 1000);
        Integer(opening, "사용자 스트림 I/O 버퍼", "바이트", () => c.IOStreamBufferSize, v => c.IOStreamBufferSize = v, 4096, 67108864);
        Flags(opening, "형식 플래그 · 다음 입력 열 때", () => c.FormatFlags, v => c.FormatFlags = v);
        var timeouts = Group("인터럽트 및 시간 제한", () =>
        {
            var defaults = Defaults();
            c.AllowInterrupts = defaults.AllowInterrupts; c.AllowReadInterrupts = defaults.AllowReadInterrupts;
            c.AllowTimeouts = defaults.AllowTimeouts; c.ExcludeInterruptFmts = defaults.ExcludeInterruptFmts.ToList();
            c.OpenTimeout = defaults.OpenTimeout; c.CloseTimeout = defaults.CloseTimeout;
            c.ReadTimeout = defaults.ReadTimeout; c.ReadLiveTimeout = defaults.ReadLiveTimeout; c.MaxErrors = defaults.MaxErrors;
            c.SeekTimeout = defaults.SeekTimeout;
        }, advanced);
        Toggle(timeouts, "인터럽트 허용", "다음 입력을 열 때 사용자 인터럽트 콜백을 사용합니다.", () => c.AllowInterrupts, v => c.AllowInterrupts = v);
        Toggle(timeouts, "읽기 작업 인터럽트", "프로토콜이 지원하면 읽기 작업을 중단할 수 있게 합니다.", () => c.AllowReadInterrupts, v => c.AllowReadInterrupts = v);
        Toggle(timeouts, "시간 제한 확인", "시간 제한에는 인터럽트와 프로토콜 지원이 필요합니다. 모든 프로토콜 작업을 강제로 취소할 수는 없습니다.", () => c.AllowTimeouts, v => c.AllowTimeouts = v);
        TextEntry(timeouts, "인터럽트 제외 형식 · 쉼표로 구분", () => string.Join(", ", c.ExcludeInterruptFmts ?? []),
            v => c.ExcludeInterruptFmts = v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        Duration(timeouts, "열기 시간 제한", "초", () => c.OpenTimeout, v => c.OpenTimeout = v, positive: true);
        Duration(timeouts, "닫기 시간 제한", "초", () => c.CloseTimeout, v => c.CloseTimeout = v, positive: true);
        Duration(timeouts, "읽기 시간 제한", "초", () => c.ReadTimeout, v => c.ReadTimeout = v, positive: true);
        Duration(timeouts, "라이브 읽기 시간 제한", "초", () => c.ReadLiveTimeout, v => c.ReadLiveTimeout = v, positive: true);
        Duration(timeouts, "탐색 시간 제한", "초", () => c.SeekTimeout, v => c.SeekTimeout = v, positive: true);
        Integer(timeouts, "최대 디먹싱 오류", "개", () => c.MaxErrors, v => c.MaxErrors = v, 1, 100000);
        var nested = Group("하위 입력", () =>
        {
            var defaults = Defaults();
            c.FormatOptToUnderlying = defaults.FormatOptToUnderlying; c.DefaultHTTPQueryToUnderlying = defaults.DefaultHTTPQueryToUnderlying;
            c.ExtraHTTPQueryParamsToUnderlying = new(defaults.ExtraHTTPQueryParamsToUnderlying);
        }, advanced);
        nested.Children.Add(Text("하위 입력을 여는 형식에 적용됩니다. 해당 컨텍스트를 열 때 사용되며, 편집해도 현재 입력을 다시 열지는 않습니다.", true));
        Toggle(nested, "형식 옵션 전달", "형식 옵션을 하위 형식 컨텍스트에 전달합니다.", () => c.FormatOptToUnderlying, v => c.FormatOptToUnderlying = v);
        Toggle(nested, "원본 HTTP 쿼리 전달", "원본 URL 쿼리 매개변수를 하위 입력에 전달합니다.", () => c.DefaultHTTPQueryToUnderlying, v => c.DefaultHTTPQueryToUnderlying = v);
        Options(nested, () => c.ExtraHTTPQueryParamsToUnderlying, v => c.ExtraHTTPQueryParamsToUnderlying = v, "추가 HTTP 쿼리 매개변수 · 이름 / 값");
        Refresh();
    }
    static string? Whole(double value) => value == Math.Truncate(value) ? null : "정수를 입력하세요.";
}
