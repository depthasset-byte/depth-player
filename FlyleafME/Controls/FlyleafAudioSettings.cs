using static Flyleaf.Controls.WPF.FlyleafPanelUI;
using FlyleafLib.MediaPlayer;

namespace Flyleaf.Controls.WPF;

/// <summary>Audio preferences, separate from current tracks, volume, mute and synchronization.</summary>
public sealed class FlyleafAudioSettings : FlyleafSettingsEditor
{
    protected override NotifyPropertyChanged SelectConfig(Player target) => target.Config.Audio;
    protected override void Build()
    {
        BeginPage("오디오");
        if (config is not Config.AudioConfig c || player is not { } target) return;
        Config.AudioConfig Defaults() => FlyleafSettingsReset.GetDefaults(this).Audio;
        var languages = Group("선호 언어", () => c.Languages = Defaults().Languages.ToList());
        languages.Children.Add(Text("맨 위가 1순위입니다. 다음 입력의 오디오를 고를 때 사용되며 현재 트랙은 바꾸지 않습니다. 최소 하나는 남겨 두세요.", true));
        Languages(languages, () => c.Languages, v => c.Languages = v);
        var volume = Group("볼륨 동작", () => { var defaults = Defaults(); c.VolumeOffset = defaults.VolumeOffset; c.VolumeMax = defaults.VolumeMax; });
        Integer(volume, "볼륨 조절 단위", "%", () => c.VolumeOffset, v => c.VolumeOffset = v, 1, 100);
        Integer(volume, "최대 볼륨", "%", () => c.VolumeMax, v => c.VolumeMax = v, 1, 1000);
        volume.Children.Add(Text("최대 볼륨은 초기화할 때를 포함해 현재 출력 게인을 즉시 바꾸며, 이후 볼륨 조절 범위도 정합니다. 현재 볼륨과 음소거는 오디오 패널에서 설정합니다.", true));
        var synchronization = Group("싱크 조절 단위", () => { var defaults = Defaults(); c.DelayOffset = defaults.DelayOffset; c.DelayOffset2 = defaults.DelayOffset2; });
        DelayStep(synchronization, "싱크 단위", () => c.DelayOffset, v => c.DelayOffset = v);
        DelayStep(synchronization, "싱크 단위 2", () => c.DelayOffset2, v => c.DelayOffset2 = v);
        synchronization.Children.Add(Text("이후의 싱크 조절 동작에 사용됩니다. 값을 바꿔도 현재 오디오 싱크는 바뀌지 않습니다.", true));
        var advanced = Advanced();
        FlyleafAudioFilterList? filterEditor = null;
        var filters = Group("오디오 필터 · 실험적", () => { c.Filters = Defaults().Filters?.Select(f => new FlyleafLib.MediaFramework.MediaDecoder.Filter { Name = f.Name, Id = f.Id, Args = f.Args }).ToList(); filterEditor?.RefreshValues(true); }, advanced);
        filters.Children.Add(Text("순서가 있는 FFmpeg 필터 체인입니다. 변경 사항은 스트림 열기나 재생 동작 등으로 필터 그래프를 다시 만들 때 적용되며, 편집만으로 현재 그래프를 다시 불러오지는 않습니다. 잘못된 이름이나 인수는 디코더가 알려 줍니다.", true));
        filterEditor = new FlyleafAudioFilterList(() => c.Filters, v => c.Filters = v, action => Run(action));
        filters.Children.Add(filterEditor); RefreshWith(() => filterEditor.RefreshValues());
        var queue = Group("디코더 프레임 대기열", () => c.MaxFrames = Defaults().MaxFrames, advanced, () => !target.Audio.IsOpened);
        Integer(queue, "최대 디코딩 프레임", "프레임", () => c.MaxFrames, v => c.MaxFrames = v, 1, 64, () => !target.Audio.IsOpened);
        queue.Children.Add(Text("오디오가 닫혀 있을 때 변경하세요. 디코더가 이 크기로 오디오 버퍼를 할당하며, 오디오 스트림이 열려 있는 동안에는 잠깁니다.", true));
        var decoder = Group("디코더", () => { var defaults = Defaults(); c.MaxErrors = defaults.MaxErrors; c.Codec = defaults.Codec; c.CodecOpt = new(defaults.CodecOpt); }, advanced);
        Integer(decoder, "최대 디코딩 오류", "개", () => c.MaxErrors, v => c.MaxErrors = v, 1, 100000);
        decoder.Children.Add(Text("오류 한도는 디코더가 다음에 실행될 때 읽힙니다. 디코더 이름과 옵션은 다음에 오디오 디코더를 열 때 적용되며, 이 페이지에서 미디어를 다시 열지는 않습니다.", true));
        TextEntry(decoder, "디코더 지정 · 비워 두면 자동 선택", () => c.Codec ?? "", v => c.Codec = v,
            v => v.Any(char.IsWhiteSpace) ? "공백 없는 디코더 이름을 입력하거나, 비워 두어 자동 선택하세요." : null);
        Options(decoder, () => c.CodecOpt, v => c.CodecOpt = v);
        decoder.Children.Add(Text("고급 코덱 이름과 옵션 값은 디코더에 그대로 전달됩니다. 지원하지 않는 이름이나 값이면 다음 스트림이 열리지 않을 수 있습니다.", true));
        Refresh();
    }
}
