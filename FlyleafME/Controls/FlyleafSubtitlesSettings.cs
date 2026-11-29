using static Flyleaf.Controls.WPF.FlyleafPanelUI;
using FlyleafLib.MediaPlayer;
using Flyleaf.FFmpeg;

namespace Flyleaf.Controls.WPF;

/// <summary>Subtitle selection/search and decoder preferences, without current stream state.</summary>
public sealed class FlyleafSubtitlesSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Subtitles;
    protected override void Build()
    {
        BeginPage("자막");
        if (config is not Config.SubtitlesConfig c) return;
        Config Defaults() => FlyleafSettingsReset.GetDefaults(this);
        var appearance = new FlyleafSubtitleAppearanceEditor { ShowResetButton = false };
        var textAppearance = Group("글자 모양", appearance.Reset);
        appearance.SetBinding(FlyleafSubtitleAppearanceEditor.OptionsProperty, new System.Windows.Data.Binding("Context.UIConfig.Subtitles") { Source = this });
        textAppearance.Children.Add(appearance);
        var languages = Group("선호 언어", () => c.Languages = Defaults().Subtitles.Languages.ToList());
        languages.Children.Add(Text("맨 위가 1순위입니다. 이후 자막 선택과 검색에 사용되며, 현재 트랙은 바뀌지 않습니다. 하나 이상은 남겨 두어야 합니다.", true));
        Languages(languages, () => c.Languages, v => c.Languages = v);
        var search = Group("자막 검색", () =>
        {
            var defaults = Defaults().Subtitles;
            c.SearchLocalOnInputType = defaults.SearchLocalOnInputType.ToList();
            c.SearchOnlineOnInputType = defaults.SearchOnlineOnInputType.ToList();
            if (c.SearchLocal != defaults.SearchLocal) c.SearchLocal = defaults.SearchLocal;
            if (c.SearchOnline != defaults.SearchOnline) c.SearchOnline = defaults.SearchOnline;
        });
        Toggle(search, "로컬 자막 검색", "설치된 플러그인으로 이후 로컬 검색을 할 때 사용됩니다. 켜도 현재 영상에 대한 검색이 바로 실행되지는 않습니다.", () => c.SearchLocal, v => c.SearchLocal = v);
        InputTypes(search, "로컬 검색 대상 입력 유형", () => c.SearchLocalOnInputType, v => c.SearchLocalOnInputType = v);
        Toggle(search, "온라인 자막 검색", "켜면 설치된 플러그인으로 현재 영상의 자막을 바로 검색할 수 있습니다. 제공자 사용 여부와 인증 정보는 플러그인에서 설정합니다.", () => c.SearchOnline, v => c.SearchOnline = v);
        InputTypes(search, "온라인 검색 대상 입력 유형", () => c.SearchOnlineOnInputType, v => c.SearchOnlineOnInputType = v);
        search.Children.Add(Text("'모든 유형'을 고르거나 입력 유형을 제한하세요. 검색을 막으려면 해당 검색 스위치를 끄세요. 제한 목록에서는 최소 한 가지 유형이 선택된 상태로 남습니다.", true));
        var synchronization = Group("싱크 간격", () => { var defaults = Defaults().Subtitles; c.DelayOffset = defaults.DelayOffset; c.DelayOffset2 = defaults.DelayOffset2; });
        DelayStep(synchronization, "싱크 간격", () => c.DelayOffset, v => c.DelayOffset = v);
        DelayStep(synchronization, "싱크 간격 2", () => c.DelayOffset2, v => c.DelayOffset2 = v);
        synchronization.Children.Add(Text("이후 싱크 조절 동작에 사용됩니다. 현재 자막 싱크, 켜기/끄기, 트랙은 자막 패널에서 조정합니다.", true));
        var advanced = Advanced();
        if (player?.Config.Video is { } video)
        {
            Observe(video);
            var bitmap = Group("비트맵 자막 크기 조정", () => video.BitmapSubsScaleQuality = Defaults().Video.BitmapSubsScaleQuality, advanced);
            Choice(bitmap, "크기 조정 품질", () => video.BitmapSubsScaleQuality, v => video.BitmapSubsScaleQuality = v,
                [(SwsFlags.FastBilinear | SwsFlags.Bitexact, "Fast bilinear (빠름)"), (SwsFlags.Bilinear | SwsFlags.Bitexact, "Bilinear"),
                 (SwsFlags.Bicubic | SwsFlags.Bitexact, "Bicubic"), (SwsFlags.Lanczos | SwsFlags.Bitexact, "Lanczos")]);
            bitmap.Children.Add(Text("렌더러가 다음에 비트맵 자막 스케일러를 만들 때 적용됩니다. 텍스트 자막 스타일은 바뀌지 않으며, 현재 비트맵을 다시 만들지도 않습니다.", true));
        }
        var decoder = Group("디코더", () =>
        {
            var defaults = Defaults().Subtitles;
            c.MaxFrames = defaults.MaxFrames; c.MaxErrors = defaults.MaxErrors;
            c.Codec = defaults.Codec; c.CodecOpt = new(defaults.CodecOpt);
        }, advanced);
        Integer(decoder, "최대 디코딩 프레임 수", "프레임", () => c.MaxFrames, v => c.MaxFrames = v, 1, 1000);
        Integer(decoder, "최대 디코딩 오류 수", "개", () => c.MaxErrors, v => c.MaxErrors = v, 1, 100000);
        decoder.Children.Add(Text("프레임 제한은 현재 대기열에 바로 적용됩니다. 오류 제한은 디코더가 다음에 실행될 때 읽힙니다. 디코더 이름과 옵션은 다음에 자막 디코더를 열 때 적용되며, 이 페이지에서 미디어를 다시 열지는 않습니다.", true));
        TextEntry(decoder, "디코더 지정 · 비워 두면 자동 선택", () => c.Codec ?? "", v => c.Codec = v,
            v => v.Any(char.IsWhiteSpace) ? "공백 없는 디코더 이름을 입력하거나, 자동 선택하려면 비워 두세요." : null);
        Options(decoder, () => c.CodecOpt, v => c.CodecOpt = v);
        decoder.Children.Add(Text("고급 코덱 이름과 옵션 값은 디코더에 그대로 전달됩니다. 지원하지 않는 이름이나 값을 쓰면 다음 스트림이 열리지 않을 수 있습니다.", true));
        Refresh();
    }
}
