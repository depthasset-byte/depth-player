using System.IO;

namespace Flyleaf;

internal static class PlaylistDocumentFiles
{
    internal const int MaximumDocumentBytes = 16 * 1024 * 1024;

    internal static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        // Validate before opening/reading: a movie selected in a playlist dialog
        // must never be accumulated in memory as playlist text.
        if (!FlyleafPlaylistSerializer.IsSupportedExtension(Path.GetExtension(path)))
            throw new FormatException("재생목록(.fpls, .m3u, .m3u8, .pls)을 선택하세요. 미디어 파일을 재생하려면 [미디어 열기] 또는 [재생목록 → 파일 추가]를 사용한 뒤 재생하세요.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ReadTextAsync(stream, cancellationToken);
    }

    internal static async Task<string> ReadTextAsync(Stream source, CancellationToken cancellationToken, System.Text.Encoding? encoding = null)
    {
        // Bound both files and chunked HTTP responses before decoding/accumulating text.
        if (source.CanSeek && source.Length - source.Position > MaximumDocumentBytes) throw TooLarge();
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, MaximumDocumentBytes - bytes.Length + 1)), cancellationToken);
            if (count == 0) break;
            if (bytes.Length + count > MaximumDocumentBytes) throw TooLarge();
            bytes.Write(buffer, 0, count);
        }
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, encoding ?? System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    internal static FormatException TooLarge() => new("재생목록 문서는 16 MiB까지만 열 수 있습니다. 더 작은 재생목록을 선택하세요. 미디어 파일은 미디어로 열어야 합니다.");
}
