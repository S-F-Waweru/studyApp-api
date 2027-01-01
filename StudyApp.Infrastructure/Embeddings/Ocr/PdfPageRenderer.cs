using PDFtoImage;
using SkiaSharp;

namespace StudyApp.Infrastructure.Embeddings.Ocr;

#pragma warning disable CA1416 // the renderer supports Windows, Linux and macOS, which is everywhere the API runs

// Draws a whole PDF page as an image. Rendering (instead of pulling out the embedded pictures) copes with
// every image format, pages built from strips, and rotation.
public static class PdfPageRenderer
{
    private const int OcrDpi = 300;       // what Tesseract is trained on
    private const int OcrMaxSide = 4200;  // oversized pages (posters, printed screenshots) would exhaust memory
    private const int ReaderMaxSide = 1800; // online models shrink larger images anyway

    // null = nothing is printed on the page
    public static byte[]? ForOcr(byte[] pdf, int pageNumber)
    {
        using var bitmap = Render(pdf, pageNumber, OcrDpi, OcrMaxSide, grayscale: true);
        return IsBlank(bitmap) ? null : Encode(bitmap, SKEncodedImageFormat.Png, 100);
    }

    public static byte[] ForOnlineReader(byte[] pdf, int pageNumber)
    {
        using var bitmap = Render(pdf, pageNumber, OcrDpi, ReaderMaxSide, grayscale: false);
        return Encode(bitmap, SKEncodedImageFormat.Jpeg, 85);
    }

    private static SKBitmap Render(byte[] pdf, int pageNumber, int dpi, int maxSide, bool grayscale)
    {
        var page = new Index(pageNumber - 1);
        var size = Conversion.GetPageSize(pdf, page);
        var longestInches = Math.Max(size.Width, size.Height) / 72f;
        if (longestInches * dpi > maxSide) dpi = Math.Max(1, (int)(maxSide / longestInches));

        return Conversion.ToImage(pdf, page, options: new RenderOptions(Dpi: dpi, Grayscale: grayscale));
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality)
    {
        using var data = bitmap.Encode(format, quality);
        return data.ToArray();
    }

    private static bool IsBlank(SKBitmap bitmap)
    {
        const int step = 4;
        int sampled = 0, marked = 0;
        var background = Brightness(bitmap.GetPixel(bitmap.Width / 50, bitmap.Height / 50));

        for (var y = 0; y < bitmap.Height; y += step)
            for (var x = 0; x < bitmap.Width; x += step)
            {
                sampled++;
                if (Math.Abs(Brightness(bitmap.GetPixel(x, y)) - background) > 25) marked++; // low enough for faint pencil
            }

        return marked < sampled * 0.0003;
    }

    private static int Brightness(SKColor c) => (c.Red + c.Green + c.Blue) / 3;
}
