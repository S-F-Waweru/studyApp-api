using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using StudyApp.Application.Ai;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;
using StudyApp.Infrastructure.Embeddings.Ocr;
using StudyApp.Infrastructure.Embeddings.Readers;

namespace StudyApp.Tests;

public class OcrTests
{
    private const string Header = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n";

    [Fact]
    public void Tsv_becomes_paragraphs_with_split_words_joined_and_specks_dropped()
    {
        var text = TesseractOcr.ParseTsv(Header
            + "4\t1\t1\t1\t1\t0\t0\t0\t9\t9\t-1\t\n"
            + "5\t1\t1\t1\t1\t1\t0\t0\t9\t9\t96.5\tAn\n5\t1\t1\t1\t1\t2\t0\t0\t9\t9\t95\texam-\n"
            + "5\t1\t1\t1\t2\t1\t0\t0\t9\t9\t94\tple\n5\t1\t1\t1\t2\t2\t0\t0\t9\t9\t12\tx7q\n"
            + "5\t1\t2\t1\t1\t1\t0\t0\t9\t9\t91\tSecond\r\n");

        Assert.Equal(["An example", "Second"], text.Paragraphs);
        Assert.InRange(text.Confidence, 70, 97);
    }

    [Theory]
    [InlineData(95, true, 0)]  // read well here: never leaves the server
    [InlineData(40, true, 1)]  // read badly: the online reader is asked
    [InlineData(40, false, 0)] // no online reader set up, even though the chat itself is online
    public async Task Only_badly_read_pages_go_online_and_only_when_enabled(double confidence, bool enabled, int expectedCalls)
    {
        var vision = new FakeVision();

        var pages = await Reader(confidence, enabled, vision).ReadAsync(ScannedPdf("Hello"), [1]);

        Assert.Equal(expectedCalls, vision.Calls);
        Assert.Equal(expectedCalls == 1 ? "online text" : "local text", Assert.Single(pages[1]));
    }

    [Fact]
    public async Task A_failing_online_reader_keeps_the_local_text()
    {
        var vision = new FakeVision { Error = new InvalidOperationException("needs credits") };

        var pages = await Reader(40, true, vision).ReadAsync(ScannedPdf("Hello"), [1]);

        Assert.Equal("local text", Assert.Single(pages[1]));
    }

    [Fact]
    public async Task Blank_pages_are_skipped()
    {
        var vision = new FakeVision();
        Assert.Empty(await Reader(40, true, vision).ReadAsync(ScannedPdf(""), [1]));
        Assert.Equal(0, vision.Calls);
    }

    [Fact]
    public void Faint_writing_is_not_mistaken_for_a_blank_page() =>
        Assert.NotNull(PdfPageRenderer.ForOcr(ScannedPdf("faint pencil", new SKColor(165, 165, 165), new SKColor(205, 205, 205)), 1));

    [Fact]
    public void The_chat_key_is_reused_only_for_the_same_service()
    {
        var settings = Settings(enabled: true);
        settings.ChatApiKey = "chat-key";
        Assert.Equal("chat-key", settings.ToPageReaderConfig()!.ApiKey);

        settings.VisionBaseUrl = "https://elsewhere.example";
        Assert.Null(settings.ToPageReaderConfig()!.ApiKey);
    }

    [SkippableFact]
    public async Task A_scanned_pdf_is_read_by_the_real_tesseract()
    {
        var pdf = ScannedPdf("Mitochondria make energy");
        Assert.Equal([1], new PdfTextExtractor().Extract(pdf).ScannedPages);

        try
        {
            var text = await new TesseractOcr(new OcrOptions()).ReadAsync(PdfPageRenderer.ForOcr(pdf, 1)!);
            Assert.Contains("Mitochondria make energy", string.Join(' ', text.Paragraphs));
        }
        catch (OcrUnavailableException)
        {
            Skip.If(true, "Tesseract is not installed");
        }
    }

    private static ScannedPageReader Reader(double confidence, bool enabled, FakeVision vision) =>
        new(new FakeOcr(confidence), new OcrOptions(), new FakeSettings(Settings(enabled)), [vision], NullLogger<ScannedPageReader>.Instance);

    private static AiSettings Settings(bool enabled) => new()
    {
        ChatProvider = AiProviderType.OpenAiCompatible, ChatBaseUrl = "https://api.example", ChatModel = "chat",
        VisionBaseUrl = enabled ? "https://api.example" : null, VisionModel = enabled ? "vision" : null,
        VisionProvider = enabled ? AiProviderType.OpenAiCompatible : null
    };

    // one page holding nothing but a picture, like a scanner makes
    private static byte[] ScannedPdf(string text, SKColor? inkColor = null, SKColor? paper = null)
    {
        using var picture = new SKBitmap(1700, 2200);
        using (var canvas = new SKCanvas(picture))
        using (var font = new SKFont(SKTypeface.Default, 72))
        using (var ink = new SKPaint { Color = inkColor ?? SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(paper ?? SKColors.White);
            canvas.DrawText(text, 150, 400, SKTextAlign.Left, font, ink);
        }

        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream))
        {
            var page = document.BeginPage(612, 792);
            using var image = SKImage.FromBitmap(picture);
            page.DrawImage(image, new SKRect(0, 0, 612, 792), SKSamplingOptions.Default);
            document.EndPage();
            document.Close();
        }
        return stream.ToArray();
    }

    private sealed class FakeOcr(double confidence) : IOcrEngine
    {
        public Task<OcrText> ReadAsync(byte[] image, CancellationToken ct) => Task.FromResult(new OcrText(["local text"], confidence));
    }

    private sealed class FakeSettings(AiSettings settings) : IAiSettingsRepository
    {
        public Task<AiSettings> GetAsync() => Task.FromResult(settings);
        public Task UpdateAsync(AiSettings s) => Task.CompletedTask;
    }

    private sealed class FakeVision : IVisionProvider
    {
        public int Calls;
        public Exception? Error;
        public AiProviderType ProviderType => AiProviderType.OpenAiCompatible;
        public Task<string> DescribeAsync(VisionModelConfig config, byte[] image, string contentType, string prompt, CancellationToken ct)
        {
            Calls++;
            return Error is null ? Task.FromResult("online text") : Task.FromException<string>(Error);
        }
    }
}
