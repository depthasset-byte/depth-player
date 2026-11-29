using System.Windows;
using System.Windows.Media;

namespace Flyleaf.Controls.WPF;

/// <summary>Su플레이어 로고: 물방울(水) 안에 재생 표시. 브러시는 테마를 따라갑니다.</summary>
public sealed class FlyleafLogo : FrameworkElement
{
    // 물방울 외곽
    static readonly Geometry stem = Shape("M64,6 C64,6 22,52 22,82 C22,105 41,122 64,122 C87,122 106,105 106,82 C106,52 64,6 64,6 Z");
    // 아래쪽 물결(진한 색)
    static readonly Geometry leaf = Shape("M23.5,90 C36,80 48,98 64,90 C79,82 90,95 104.5,88 C101,108 84,122 64,122 C44,122 27,108 23.5,90 Z");
    // 재생 삼각형
    static readonly Geometry play = Shape("M53,62 C53,57 57,55 61,57.5 L84,73 C88,75.5 88,79.5 84,82 L61,97.5 C57,100 53,98 53,93 Z");

    public static readonly DependencyProperty MarkBrushProperty = BrushProperty(nameof(MarkBrush), ColorBrush(0x1F, 0xB6, 0xC9));
    public static readonly DependencyProperty FoldBrushProperty = BrushProperty(nameof(FoldBrush), ColorBrush(0x15, 0x7C, 0x89));
    public static readonly DependencyProperty PlayBrushProperty = BrushProperty(nameof(PlayBrush), Brushes.White);
    public static readonly DependencyProperty OutlineBrushProperty = BrushProperty(nameof(OutlineBrush), ColorBrush(32, 43, 57));
    public Brush MarkBrush { get => (Brush)GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }
    public Brush FoldBrush { get => (Brush)GetValue(FoldBrushProperty); set => SetValue(FoldBrushProperty, value); }
    public Brush PlayBrush { get => (Brush)GetValue(PlayBrushProperty); set => SetValue(PlayBrushProperty, value); }
    public Brush OutlineBrush { get => (Brush)GetValue(OutlineBrushProperty); set => SetValue(OutlineBrushProperty, value); }

    public FlyleafLogo()
    {
        IsHitTestVisible = false;
        SetResourceReference(MarkBrushProperty, "FlyleafME.LogoMarkBrush");
        SetResourceReference(FoldBrushProperty, "FlyleafME.LogoFoldBrush");
        SetResourceReference(PlayBrushProperty, "FlyleafME.LogoPlayBrush");
        SetResourceReference(OutlineBrushProperty, "FlyleafME.LogoOutlineBrush");
    }

    static DependencyProperty BrushProperty(string name, Brush fallback) => DependencyProperty.Register(name, typeof(Brush), typeof(FlyleafLogo),
        new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

    static Geometry Shape(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }
    static Brush ColorBrush(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }

    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(128, availableSize.Width), Math.Min(128, availableSize.Height));

    protected override void OnRender(DrawingContext context)
    {
        double scale = Math.Min(ActualWidth, ActualHeight) / 128;
        if (scale <= 0) return;
        context.PushTransform(new TranslateTransform((ActualWidth - 128 * scale) / 2, (ActualHeight - 128 * scale) / 2));
        context.PushTransform(new ScaleTransform(scale, scale));
        Draw(context, MarkBrush, FoldBrush, PlayBrush, OutlineBrush);
        context.Pop(); context.Pop();
    }

    static void Draw(DrawingContext context, Brush mark, Brush fold, Brush symbol, Brush outline)
    {
        context.DrawGeometry(mark, null, stem);
        context.DrawGeometry(fold, null, leaf);
        context.DrawGeometry(symbol, new Pen(outline, 2) { LineJoin = PenLineJoin.Round }, play);
    }

    /// <summary>Vector ImageSource for WPF Window.Icon; Windows rasterizes at the requested native icon size.</summary>
    public static DrawingImage CreateImageSource(Brush mark, Brush fold, Brush symbol, Brush outline)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 128, 128));
            Draw(context, mark, fold, symbol, outline);
        }
        return new DrawingImage(drawing);
    }
}
