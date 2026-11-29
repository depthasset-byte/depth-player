using System.Text.RegularExpressions;

namespace Flyleaf.Controls.WPF;

public enum FlyleafPluginOptionKind { Text, Boolean, Integer, Choice, Folder, File }

/// <summary>Optional presentation metadata. Stored plugin values remain strings.</summary>
public sealed record FlyleafPluginOptionDescription(string Label, string Group = "일반",
    FlyleafPluginOptionKind Kind = FlyleafPluginOptionKind.Text, string Help = "", string Unit = "",
    long Minimum = int.MinValue, long Maximum = int.MaxValue, string[]? Choices = null, int MultipleOf = 1);

internal static class FlyleafPluginOptionDescriptions
{
    internal static string Label(string key) => KoreanLabels.TryGetValue(key, out var label) ? label
        : Regex.Replace(key, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");

    // Korean display names for player key-binding actions and OSD positions (keys stay the enum names).
    static readonly Dictionary<string, string> KoreanLabels = new(StringComparer.Ordinal)
    {
        ["Custom"] = "사용자 동작",
        ["ForceIdle"] = "강제 유휴 상태", ["ForceActive"] = "강제 활성 상태", ["ForceFullActive"] = "강제 완전 활성 상태",
        ["AudioDelayAdd"] = "오디오 싱크 늘리기", ["AudioDelayAdd2"] = "오디오 싱크 늘리기 2",
        ["AudioDelayRemove"] = "오디오 싱크 줄이기", ["AudioDelayRemove2"] = "오디오 싱크 줄이기 2",
        ["ToggleMute"] = "음소거 전환", ["VolumeUp"] = "볼륨 높이기", ["VolumeDown"] = "볼륨 낮추기",
        ["SubtitlesDelayAdd"] = "자막 싱크 늘리기", ["SubtitlesDelayAdd2"] = "자막 싱크 늘리기 2",
        ["SubtitlesDelayRemove"] = "자막 싱크 줄이기", ["SubtitlesDelayRemove2"] = "자막 싱크 줄이기 2",
        ["CopyToClipboard"] = "클립보드에 복사", ["CopyItemToClipboard"] = "항목을 클립보드에 복사",
        ["OpenFromClipboard"] = "클립보드에서 열기", ["OpenFromFileDialog"] = "파일 열기",
        ["Stop"] = "정지", ["Pause"] = "일시정지", ["Play"] = "재생", ["TogglePlayPause"] = "재생 / 일시정지",
        ["ToggleReversePlayback"] = "역재생 전환", ["ToggleLoopPlayback"] = "반복 재생 전환", ["Flush"] = "버퍼 비우기",
        ["TakeSnapshot"] = "스크린샷",
        ["NormalScreen"] = "일반 화면", ["FullScreen"] = "전체 화면", ["ToggleFullScreen"] = "전체 화면 전환",
        ["ToggleAudio"] = "오디오 켜기/끄기", ["ToggleVideo"] = "영상 켜기/끄기", ["ToggleSubtitles"] = "자막 켜기/끄기",
        ["ToggleKeepRatio"] = "화면 비율 유지 전환", ["ToggleHWAcceleration"] = "하드웨어 가속 전환",
        ["ToggleRecording"] = "녹화 시작/중지", ["ToggleSeekAccurate"] = "정확한 탐색 전환",
        ["SeekForward"] = "앞으로 탐색", ["SeekBackward"] = "뒤로 탐색",
        ["SeekForward2"] = "앞으로 탐색 2", ["SeekBackward2"] = "뒤로 탐색 2",
        ["SeekForward3"] = "앞으로 탐색 3", ["SeekBackward3"] = "뒤로 탐색 3",
        ["SpeedAdd"] = "재생 속도 올리기", ["SpeedAdd2"] = "재생 속도 올리기 2",
        ["SpeedRemove"] = "재생 속도 낮추기", ["SpeedRemove2"] = "재생 속도 낮추기 2",
        ["ShowNextFrame"] = "다음 프레임", ["ShowPrevFrame"] = "이전 프레임",
        ["ResetAll"] = "모두 초기화", ["ZoomIn"] = "확대", ["ZoomOut"] = "축소",
        ["SeekToStart"] = "처음으로 이동", ["SeekToEnd"] = "끝으로 이동",
        ["OpenNextItem"] = "다음 항목 열기", ["OpenPrevItem"] = "이전 항목 열기",
        ["TopLeft"] = "왼쪽 위", ["TopRight"] = "오른쪽 위", ["BottomLeft"] = "왼쪽 아래", ["BottomRight"] = "오른쪽 아래",
    };

    internal static FlyleafPluginOptionDescription Describe(string plugin, string key, string defaultValue, Type? declaredType)
    {
        if (plugin.Equals("YTDLP", StringComparison.OrdinalIgnoreCase) && Ytdlp.TryGetValue(key, out var known)) return known;
        if ((plugin.Equals("BitSwarm", StringComparison.OrdinalIgnoreCase) || plugin.Equals("BitSwarmPlugin", StringComparison.OrdinalIgnoreCase)) && BitSwarm.TryGetValue(key, out var torrent)) return torrent;
        var kind = declaredType == typeof(bool) || declaredType == null && bool.TryParse(defaultValue, out _) ? FlyleafPluginOptionKind.Boolean :
            declaredType == typeof(int) || declaredType == typeof(long) ? FlyleafPluginOptionKind.Integer : FlyleafPluginOptionKind.Text;
        if (declaredType?.IsEnum == true) return new(Label(key), Kind: FlyleafPluginOptionKind.Choice, Choices: Enum.GetNames(declaredType));
        return new(Label(key), Kind: kind);
    }

    static readonly Dictionary<string, FlyleafPluginOptionDescription> BitSwarm = new(StringComparer.Ordinal)
    {
        ["FolderComplete"] = new("완료된 파일", "저장소", FlyleafPluginOptionKind.Folder, "다음 토렌트 세션부터 사용됩니다."),
        ["FolderIncomplete"] = new("미완료 파일", "저장소", FlyleafPluginOptionKind.Folder, "다음 토렌트 세션부터 사용됩니다."),
        ["FolderTorrents"] = new("토렌트 파일", "저장소", FlyleafPluginOptionKind.Folder, "다음 토렌트 세션부터 사용됩니다."),
        ["TrackersPath"] = new("추가 트래커 파일", "피어 검색", FlyleafPluginOptionKind.File, "트래커 URL을 한 줄에 하나씩 적은 파일입니다 (선택 사항). 다음 토렌트 세션부터 사용됩니다."),
        ["EnablePEX"] = new("피어 교환 (PEX)", "피어 검색", FlyleafPluginOptionKind.Boolean),
        ["EnableDHT"] = new("분산 해시 테이블 (DHT)", "피어 검색", FlyleafPluginOptionKind.Boolean),
        ["EnableTrackers"] = new("트래커 사용", "피어 검색", FlyleafPluginOptionKind.Boolean),
        ["PeersFromTracker"] = new("트래커당 피어 수", "피어 검색", FlyleafPluginOptionKind.Integer, "−1이면 최대로 요청합니다.", Minimum: -1),
        ["MaxTotalConnections"] = new("최대 전체 연결 수", "연결", FlyleafPluginOptionKind.Integer, Minimum: 1),
        ["MaxNewConnections"] = new("최대 신규 연결 수", "연결", FlyleafPluginOptionKind.Integer, Minimum: 1),
        ["ConnectionTimeout"] = new("연결 시간 제한", "연결", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 1),
        ["HandshakeTimeout"] = new("핸드셰이크 시간 제한", "연결", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 1),
        ["MetadataTimeout"] = new("메타데이터 시간 제한", "전송", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 1),
        ["MetadataParallelReq"] = new("병렬 메타데이터 요청 수", "전송", FlyleafPluginOptionKind.Integer, "2의 배수여야 합니다. 다음 토렌트 세션부터 사용됩니다.", Minimum: 2, MultipleOf: 2),
        ["PieceTimeout"] = new("조각 시간 제한", "전송", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 1),
        ["PieceRetries"] = new("조각 재시도 횟수", "전송", FlyleafPluginOptionKind.Integer, Minimum: 0),
        ["BlockRequests"] = new("피어당 블록 요청 수", "전송", FlyleafPluginOptionKind.Integer, Minimum: 1),
        ["DownloadNext"] = new("다음 항목 다운로드", "재생", FlyleafPluginOptionKind.Boolean),
        ["EnableBuffering"] = new("버퍼링 시간 제한 사용", "재생", FlyleafPluginOptionKind.Boolean),
        ["PieceBufferTimeout"] = new("버퍼링 조각 시간 제한", "재생", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 1),
        ["PieceBufferRetries"] = new("버퍼링 조각 재시도 횟수", "재생", FlyleafPluginOptionKind.Integer, Minimum: 0),
        ["Verbosity"] = new("로그 상세 수준", "고급", FlyleafPluginOptionKind.Integer, "0은 최소, 4는 가장 자세합니다.", Minimum: 0, Maximum: 4),
        ["LogTracker"] = new("트래커 로그", "고급", FlyleafPluginOptionKind.Boolean),
        ["LogPeer"] = new("피어 로그", "고급", FlyleafPluginOptionKind.Boolean),
        ["LogDHT"] = new("DHT 로그", "고급", FlyleafPluginOptionKind.Boolean),
        ["LogStats"] = new("통계 로그", "고급", FlyleafPluginOptionKind.Boolean),
        ["PreventTimePeriods"] = new("타이머 주기 변경 방지", "고급", FlyleafPluginOptionKind.Boolean)
    };

    // Source: SuRGeoNix/Flyleaf.Plugins.YTDLP, Plugin/YTDLP.cs. Only keys supplied by
    // the installed version are presented; extra/new keys retain an editable fallback.
    static readonly Dictionary<string, FlyleafPluginOptionDescription> Ytdlp = new(StringComparer.Ordinal)
    {
        ["ForceExtract"] = new("항상 yt-dlp 사용", "추출", FlyleafPluginOptionKind.Boolean, "직접 미디어 파일처럼 보이는 URL도 추출합니다."),
        ["ForwardCookies"] = new("미디어 요청에 쿠키 전달", "추출", FlyleafPluginOptionKind.Boolean),
        ["UseHttpChunkSize"] = new("HTTP 청크 크기 사용", "추출", FlyleafPluginOptionKind.Boolean),
        ["AllowTranslatedSubtitles"] = new("번역된 자막 포함", "추출", FlyleafPluginOptionKind.Boolean),
        ["OpenTimeoutSeconds"] = new("추출 시간 제한", "추출", FlyleafPluginOptionKind.Integer, Unit: "초", Minimum: 5, Maximum: 600),
        ["BrowserCookies"] = new("브라우저 쿠키 사용", "브라우저 쿠키", FlyleafPluginOptionKind.Boolean, "브라우저 확장 프로그램이 필요하며, 확장 프로그램 옵션 페이지에서 앱을 승인해야 합니다. URL에 필요할 때 플러그인이 브라우저 연결을 설정합니다."),
        ["BrowserCookiesSource"] = new("브라우저", "브라우저 쿠키", FlyleafPluginOptionKind.Choice, Choices: ["Auto", "Chrome", "Brave"]),
        ["BrowserCookiesMode"] = new("브라우저 창", "브라우저 쿠키", FlyleafPluginOptionKind.Choice, "비공개/자동을 쓰려면 확장 프로그램에 시크릿(비공개) 모드 권한도 필요합니다.", Choices: ["Normal", "Private", "Auto"]),
        ["BrowserCookiesTimeoutMs"] = new("브라우저 응답 시간 제한", "브라우저 쿠키", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 200, Maximum: 10000),
        ["BrowserCookiesCacheSeconds"] = new("일반 창 쿠키 캐시", "브라우저 쿠키", FlyleafPluginOptionKind.Integer, Unit: "초", Minimum: 10, Maximum: 3600),
        ["PlaylistBatchSize"] = new("검색 묶음 크기", "재생목록", FlyleafPluginOptionKind.Integer, Unit: "개", Minimum: 1, Maximum: 500),
        ["PlaylistBatchDelayMs"] = new("묶음 사이 대기 시간", "재생목록", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 0, Maximum: 1000),
        ["PlaylistMaxItems"] = new("최대 검색 항목 수", "재생목록", FlyleafPluginOptionKind.Integer, "0이면 제한이 없습니다.", "개", 0, 100000),
        ["PreferredItemWaitMs"] = new("요청한 재생목록 항목 대기", "재생목록", FlyleafPluginOptionKind.Integer, Unit: "ms", Minimum: 0, Maximum: 30000),
        ["StreamRefreshMinutes"] = new("분석된 스트림 URL 갱신 주기", "고급", FlyleafPluginOptionKind.Integer, Unit: "분", Minimum: 1, Maximum: 240),
        ["MaxAvailabilityWaitSeconds"] = new("예정된 공개 대기", "고급", FlyleafPluginOptionKind.Integer, Unit: "초", Minimum: 1, Maximum: 600),
        ["ExtraArguments"] = new("추가 yt-dlp 인수", "고급", Help: "이후 추출 명령에 전달됩니다. 기존 추가 인수는 그대로 유지됩니다.")
    };
}
