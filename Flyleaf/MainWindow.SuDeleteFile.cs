using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace Flyleaf;

// Su플레이어: 보던 중 Del → 확인 창(Enter = 삭제) → 다음 항목으로 넘기고 파일을 휴지통으로 삭제
public partial class MainWindow
{
    bool deletingFile;

    async void DeleteCurrentFile()
    {
        if (deletingFile || playlistDisposed) return;
        var queue = MediaElement.Queue;
        var source = queue.CurrentSource;
        var path = source?.Input ?? Player.Playlist.Url;
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal) || !File.Exists(path))
        {
            MediaElement.ShowOSD("지울 수 있는 로컬 파일이 아닙니다");
            return;
        }

        var name = Path.GetFileName(path);
        deletingFile = true;
        try
        {
            var answer = MessageBox.Show(this, $"지금 보던 파일을 삭제할까요? (휴지통으로 이동)\n\n{name}\n{Path.GetDirectoryName(path)}",
                "파일 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return;

            // 파일을 열고 있으면 지울 수 없으므로 먼저 목록에서 빼서 다음 항목으로 넘기거나 재생을 멈춤
            if (source != null && queue.Sources.Contains(source)) queue.Remove(source);
            else Player.Stop();

            string? error = null;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                error = SendToRecycleBin(path);
                if (error == null || !File.Exists(path)) { error = null; break; }
                await Task.Delay(200); // 재생기가 파일을 놓을 때까지 잠깐 기다림
            }

            if (error == null) MediaElement.ShowOSD($"휴지통으로 삭제함: {name}");
            else MessageBox.Show(this, $"파일을 삭제하지 못했습니다.\n\n{name}\n\n{error}", "파일 삭제", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { deletingFile = false; }
    }

    #region 휴지통으로 보내기 (SHFileOperation)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileOperation
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref ShFileOperation operation);

    static string? SendToRecycleBin(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var operation = new ShFileOperation
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };
        int result = SHFileOperation(ref operation);
        if (result != 0) return $"오류 코드 0x{result:X} (다른 프로그램이 파일을 쓰고 있을 수 있습니다)";
        return operation.fAnyOperationsAborted ? "삭제가 취소되었습니다" : null;
    }
    #endregion
}
