using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace StudyApp.Infrastructure.Embeddings.Ocr;

public class OcrOptions
{
    public string? TesseractPath { get; set; }          // null = look on PATH, then in the usual Windows folder
    public string Languages { get; set; } = "eng";      // "eng+fra"; each needs its Tesseract language file
    public int Parallelism { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    public double MinConfidence { get; set; } = 70;     // 0-100; below this a page counts as badly read
}

public record OcrText(IReadOnlyList<string> Paragraphs, double Confidence);

public class OcrUnavailableException(Exception inner) : Exception("Tesseract is not installed.", inner);

public interface IOcrEngine
{
    Task<OcrText> ReadAsync(byte[] image, CancellationToken ct = default);
}

// Runs the tesseract program rather than a native binding: the same code works on Windows and in the Linux
// image, and a crash on a strange page can't take the API down.
public class TesseractOcr(OcrOptions options) : IOcrEngine
{
    private const string WindowsDefault = @"C:\Program Files\Tesseract-OCR\tesseract.exe";
    private static readonly TimeSpan PageTimeout = TimeSpan.FromMinutes(2);

    public async Task<OcrText> ReadAsync(byte[] image, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(options.TesseractPath ?? (File.Exists(WindowsDefault) ? WindowsDefault : "tesseract"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in new[] { "stdin", "stdout", "-l", options.Languages, "tsv" }) start.ArgumentList.Add(argument);
        start.Environment["OMP_THREAD_LIMIT"] = "1"; // pages already run side by side

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new OcrUnavailableException(ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PageTimeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(image, timeout.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // it stopped before reading the image; its exit code and message say why
            }
            await process.WaitForExitAsync(timeout.Token);

            return process.ExitCode == 0
                ? ParseTsv(await output)
                : throw new InvalidOperationException($"Tesseract failed: {(await errors).Trim()}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Tesseract took too long on this page.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    // level page block par line word left top width height conf text
    public static OcrText ParseTsv(string tsv)
    {
        const double noise = 30; // specks and picture edges "read" as letters
        var words = tsv.Split('\n').Skip(1)
            .Select(line => line.TrimEnd('\r').Split('\t'))
            .Where(c => c.Length >= 12 && c[0] == "5" && c[11].Any(char.IsLetterOrDigit))
            .Select(c => (Paragraph: (c[2], c[3]), Line: c[4], Text: c[11].Trim(),
                          Confidence: double.Parse(c[10], CultureInfo.InvariantCulture)))
            .ToList();
        if (words.Count == 0) return new OcrText([], 0);

        // long words say more about how readable the page is than stray letters do
        var confidence = words.Sum(w => w.Confidence * w.Text.Length) / words.Sum(w => w.Text.Length);

        var paragraphs = words.Where(w => w.Confidence >= noise)
            .GroupBy(w => w.Paragraph)
            .Select(p => JoinLines(p.GroupBy(w => w.Line).Select(l => string.Join(' ', l.Select(w => w.Text)))))
            .Where(text => text.Count(char.IsLetterOrDigit) >= 3)
            .ToList();
        return new OcrText(paragraphs, confidence);
    }

    // "exam-" + "ple" is one word split by the line break
    private static string JoinLines(IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length > 1 && text[^1] == '-' && char.IsLetter(text[^2]) && char.IsLower(line[0])) text.Length--;
            else if (text.Length > 0) text.Append(' ');
            text.Append(line);
        }
        return text.ToString();
    }
}
