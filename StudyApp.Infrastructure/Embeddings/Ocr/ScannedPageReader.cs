using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using StudyApp.Application.Ai;
using StudyApp.Application.Repositories;

namespace StudyApp.Infrastructure.Embeddings.Ocr;

public interface IScannedPageReader
{
    // page number -> paragraphs; pages with nothing readable are left out
    Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> ReadAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct = default);
}

// Every page is read on this server. Only a page Tesseract reads badly goes to the online reader,
// and only when an admin has set one up.
public class ScannedPageReader(IOcrEngine ocr, OcrOptions options, IAiSettingsRepository settings,
    IEnumerable<IVisionProvider> providers, ILogger<ScannedPageReader> logger) : IScannedPageReader
{
    private const string Prompt =
        "Transcribe this scanned page exactly, in reading order, with a blank line between paragraphs. " +
        "If it has a diagram or figure, add one short paragraph describing it. " +
        "Output only the page's content, with no introduction. If the page has no content, output nothing.";

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> ReadAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct = default)
    {
        var config = (await settings.GetAsync()).ToPageReaderConfig();
        var online = config is null ? null : providers.FirstOrDefault(p => p.ProviderType == config.Provider);
        var onlineFailed = false;
        var result = new ConcurrentDictionary<int, IReadOnlyList<string>>();

        await Parallel.ForEachAsync(pages, new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = ct },
            async (page, token) =>
            {
                try
                {
                    var image = PdfPageRenderer.ForOcr(pdf, page);
                    if (image is null) return;

                    var text = await ocr.ReadAsync(image, token);
                    var paragraphs = text.Paragraphs;

                    if (text.Confidence < options.MinConfidence && online is not null && !Volatile.Read(ref onlineFailed))
                    {
                        try
                        {
                            var reply = await online.DescribeAsync(config!, PdfPageRenderer.ForOnlineReader(pdf, page), "image/jpeg", Prompt, token);
                            var better = reply.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            if (better.Length > 0) paragraphs = better;
                        }
                        catch (InvalidOperationException ex)
                        {
                            // no credits or a wrong key fails for every page: keep what Tesseract read and stop asking
                            Volatile.Write(ref onlineFailed, true);
                            logger.LogWarning("The online page reader failed, so its pages keep the local text: {Reason}", ex.Message);
                        }
                    }

                    if (paragraphs.Count > 0) result[page] = paragraphs;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OcrUnavailableException))
                {
                    logger.LogWarning(ex, "Could not read scanned page {Page}", page); // one bad page must not lose the book
                }
            });

        return result;
    }
}
