namespace Flyleaf.Controls.WPF;

public partial class FlyleafME
{
    FlyleafAlbums? albums;

    /// <summary>Su플레이어 앨범(재생목록 탭). 처음 쓸 때 만들어집니다.</summary>
    public FlyleafAlbums Albums => albums ??= new FlyleafAlbums(Queue);
}
