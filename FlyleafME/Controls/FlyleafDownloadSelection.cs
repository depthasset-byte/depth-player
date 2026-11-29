using FlyleafLib.MediaFramework.MediaContext;
using FlyleafLib.MediaFramework.MediaDemuxer;
using FlyleafLib.MediaFramework.MediaStream;

namespace Flyleaf.Controls.WPF;

// Store descriptors, not expiring CDN URLs or native stream objects, while a job is queued.
internal sealed record FlyleafDownloadSelection(string ItemTitle, int ItemIndex, FlyleafExternalChoice? Video, FlyleafExternalChoice? Audio,
    FlyleafStreamChoice[] MainStreams, FlyleafStreamChoice[] AudioStreams)
{
    internal void Apply(Downloader d)
    {
        var ctx = d.DecCtx;
        var item = ctx.Playlist.Selected ?? throw new InvalidOperationException("미디어 항목을 확인하지 못했습니다.");
        if (item.Index != ItemIndex || item.Title != ItemTitle)
            throw new InvalidOperationException("확인한 재생목록 항목이 바뀌었습니다. 다운로드할 스트림을 다시 선택하세요.");
        if (Video != null && MainStreams.Length != 0)
        {
            var selected = Video.Resolve(item.ExternalVideoStreams);
            if (!ReferenceEquals(selected, item.ExternalVideoStream) || ctx.VideoDemuxer.Disposed)
                Check(ctx.Open(selected, false).Error);
        }
        else if (MainStreams.Length != 0 && item.ExternalVideoStream != null)
            throw new InvalidOperationException("사용 가능한 영상 입력이 바뀌었습니다. 다운로드할 스트림을 다시 선택하세요.");
        if (Audio != null && AudioStreams.Length != 0)
        {
            var selected = Audio.Resolve(item.ExternalAudioStreams);
            if (!ReferenceEquals(selected, item.ExternalAudioStream) || ctx.AudioDemuxer.Disposed)
                Check(ctx.Open(selected).Error);
        }
        else if (AudioStreams.Length != 0 && item.ExternalAudioStream != null)
            throw new InvalidOperationException("사용 가능한 오디오 입력이 바뀌었습니다. 다운로드할 스트림을 다시 선택하세요.");
        // Validate both sets before changing either demuxer.
        var main = Resolve(ctx.VideoDemuxer, MainStreams);
        var audio = Resolve(ctx.AudioDemuxer, AudioStreams);
        Configure(ctx.VideoDemuxer, main); Configure(ctx.AudioDemuxer, audio);
    }

    internal static void ApplyAudioOnly(Downloader d)
    {
        var ctx = d.DecCtx;
        var main = ctx.VideoDemuxer.AudioStreams.Where(s => s.Enabled).Cast<StreamBase>().ToArray();
        var audio = ctx.AudioDemuxer.AudioStreams.Where(s => s.Enabled).Cast<StreamBase>().ToArray();
        if (main.Length == 0 && audio.Length == 0) throw new InvalidOperationException("사용할 수 있는 오디오 스트림이 없습니다.");
        Configure(ctx.VideoDemuxer, main); Configure(ctx.AudioDemuxer, audio);
    }

    internal static void ApplyVideoOnly(Downloader d)
    {
        var ctx = d.DecCtx;
        var video = ctx.VideoDemuxer.VideoStreams.Where(s => s.Enabled).Cast<StreamBase>().ToArray();
        if (video.Length == 0) throw new InvalidOperationException("사용할 수 있는 영상 스트림이 없습니다.");
        Configure(ctx.VideoDemuxer, video); Configure(ctx.AudioDemuxer, []);
    }

    static StreamBase[] Resolve(Demuxer demuxer, FlyleafStreamChoice[] choices)
    {
        if (choices.Length == 0) return [];
        if (demuxer.Disposed) throw new InvalidOperationException("선택한 스트림 입력을 더 이상 사용할 수 없습니다.");
        return choices.Select(c => demuxer.AVStreamToStream.TryGetValue(c.Index, out var s) && c == FlyleafStreamChoice.From(s) ? s :
            throw new InvalidOperationException($"스트림 #{c.Index}이(가) 바뀌었습니다. 다운로드할 스트림을 다시 선택하세요.")).ToArray();
    }
    static void Configure(Demuxer demuxer, StreamBase[] selected)
    {
        if (demuxer.Disposed) return;
        if (selected.Length == 0) { demuxer.Dispose(); return; }
        // Disable first: DisableStream resets the demuxer's primary stream pointer.
        foreach (int index in demuxer.EnabledStreams.ToArray()) demuxer.DisableStream(demuxer.AVStreamToStream[index]);
        foreach (var stream in selected) demuxer.EnableStream(stream);
    }
    internal static void Check(string? error) { if (error != null) throw new InvalidOperationException(error); }
}

internal sealed record FlyleafExternalChoice(int Index, string Signature)
{
    internal static FlyleafExternalChoice From(ExternalStream s) => new(s.Index, Describe(s));
    internal static string Describe(ExternalStream s) => s switch
    {
        ExternalVideoStream v => $"{v.Width}×{v.Height} · {v.FPS:0.##} FPS · {v.Codec} · {v.BitRate} Kbps · {v.Protocol}",
        ExternalAudioStream a => $"{a.Codec} · {a.BitRate} Kbps · {a.SampleRate} Hz · {a.ChannelLayout} · {a.Language} · {a.Protocol}",
        _ => s.Codec ?? ""
    };
    internal T Resolve<T>(IEnumerable<T> streams) where T : ExternalStream
    {
        var match = streams.FirstOrDefault(s => s.Index == Index && Describe(s) == Signature);
        return match ?? throw new InvalidOperationException("선택한 외부 입력이 바뀌었습니다. 다운로드할 스트림을 다시 선택하세요.");
    }
}

internal sealed record FlyleafStreamChoice(int Index, string Signature)
{
    internal static FlyleafStreamChoice From(StreamBase s) => new(s.StreamIndex, Describe(s));
    internal static string Describe(StreamBase s) => s switch
    {
        VideoStream v => $"#{v.StreamIndex} · {v.Width}×{v.Height} · {v.FPS:0.##} FPS · {v.Codec}",
        AudioStream a => $"#{a.StreamIndex} · {a.Codec} · {a.ChannelLayoutStr} · {a.SampleRate} Hz · {a.Language} · {a.Title}",
        _ => $"#{s.StreamIndex} · {s.Codec}"
    };
}
