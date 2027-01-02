using SkiaSharp;

namespace Mnshor.Maui.Controls;

/// <summary>
/// Pure native MAUI IDrawable for smooth finger/stylus signature drawing on a GraphicsView,
/// plus tight-cropped transparent PNG export via SkiaSharp.
/// </summary>
public sealed class SignatureCanvasDrawable : IDrawable
{
    public List<List<PointF>> Strokes { get; } = new();
    public Color InkColor { get; set; } = Color.FromArgb("#0F172A");
    public float StrokeWidth { get; set; } = 4.0f;

    public bool HasInk => Strokes.Any(s => s.Count > 1);

    public void StartStroke(PointF point)
    {
        Strokes.Add([point]);
    }

    public void AddPoint(PointF point)
    {
        if (Strokes.Count == 0)
            Strokes.Add([point]);
        else
            Strokes[^1].Add(point);
    }

    public void Clear() => Strokes.Clear();

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.SaveState();
        canvas.StrokeColor = InkColor;
        canvas.StrokeSize = StrokeWidth;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;

        foreach (var stroke in Strokes)
        {
            if (stroke.Count < 2) continue;

            var path = new PathF();
            path.MoveTo(stroke[0]);
            for (int i = 1; i < stroke.Count; i++)
            {
                var prev = stroke[i - 1];
                var curr = stroke[i];
                var midX = (prev.X + curr.X) * 0.5f;
                var midY = (prev.Y + curr.Y) * 0.5f;
                path.QuadTo(prev.X, prev.Y, midX, midY);
            }
            path.LineTo(stroke[^1]);
            canvas.DrawPath(path);
        }

        canvas.RestoreState();
    }

    public (byte[] PngBytes, double AspectRatio)? ExportTransparentPng(float exportScale = 3.0f)
    {
        var allPoints = Strokes.SelectMany(s => s).ToList();
        if (allPoints.Count < 2)
            return null;

        float minX = allPoints.Min(p => p.X);
        float maxX = allPoints.Max(p => p.X);
        float minY = allPoints.Min(p => p.Y);
        float maxY = allPoints.Max(p => p.Y);

        const float pad = 12f;
        float contentW = Math.Max(20f, maxX - minX + pad * 2);
        float contentH = Math.Max(16f, maxY - minY + pad * 2);

        int imgW = Math.Max(64, (int)Math.Ceiling(contentW * exportScale));
        int imgH = Math.Max(32, (int)Math.Ceiling(contentH * exportScale));

        using var bitmap = new SKBitmap(imgW, imgH, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var skCanvas = new SKCanvas(bitmap);
        skCanvas.Clear(SKColors.Transparent);
        skCanvas.Scale(exportScale);
        skCanvas.Translate(-minX + pad, -minY + pad);

        var skColor = new SKColor(
            (byte)Math.Round(InkColor.Red * 255),
            (byte)Math.Round(InkColor.Green * 255),
            (byte)Math.Round(InkColor.Blue * 255),
            (byte)Math.Round(InkColor.Alpha * 255));

        using var paint = new SKPaint
        {
            Color = skColor,
            StrokeWidth = StrokeWidth,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true
        };

        foreach (var stroke in Strokes)
        {
            if (stroke.Count < 2) continue;
            using var builder = new SKPathBuilder();
            builder.MoveTo(stroke[0].X, stroke[0].Y);
            for (int i = 1; i < stroke.Count; i++)
            {
                var prev = stroke[i - 1];
                var curr = stroke[i];
                builder.QuadTo(prev.X, prev.Y, (prev.X + curr.X) * 0.5f, (prev.Y + curr.Y) * 0.5f);
            }
            builder.LineTo(stroke[^1].X, stroke[^1].Y);
            using var path = builder.Detach();
            skCanvas.DrawPath(path, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded == null)
            return null;

        return (encoded.ToArray(), Math.Clamp(contentW / contentH, 0.5, 8.0));
    }
}
