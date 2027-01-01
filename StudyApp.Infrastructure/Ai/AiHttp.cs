using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StudyApp.Infrastructure.Ai;

// The one place that talks to an AI provider over HTTP, so every provider reports failures the same way.
// Failures become InvalidOperationException: callers show its message to the user.
public static partial class AiHttp
{
    [GeneratedRegex(@"/v\d+[a-z0-9]*(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSegment();

    // "https://api.groq.com/openai" -> ".../openai/v1/chat/completions", while a base that already names its
    // version (".../v1", Gemini's ".../v1beta/openai") is used as it is.
    public static string OpenAiUrl(string baseUrl, string path)
    {
        var root = baseUrl.TrimEnd('/');
        return VersionSegment().IsMatch(new Uri(root).AbsolutePath) ? $"{root}/{path}" : $"{root}/v1/{path}";
    }

    public static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, string? apiKey,
        string? model, object? body, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var host = request.RequestUri!.Authority;
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    Explain(response.StatusCode, host, model, await response.Content.ReadAsStringAsync(ct)));

            return await response.Content.ReadFromJsonAsync<T>(ct)
                ?? throw new InvalidOperationException($"{host} sent an empty response.");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                $"Could not reach {host}. Check the base URL and that the service is running.", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{host} sent a response StudyApp can't read. Check the base URL.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{host} took too long to answer. Try again.", ex);
        }
    }

    private static string Explain(HttpStatusCode status, string host, string? model, string body)
    {
        var target = model is null ? host : $"'{model}' at {host}";
        return (int)status switch
        {
            // some providers echo part of the key here, and chat users see this message: leave their text out
            401 or 403 => $"{host} rejected the API key, or the key has no access to {model ?? "this service"}.",
            402 => $"{host} needs credits or a subscription to use {model ?? "this service"}.",
            404 => $"{target} was not found. Check the model name and base URL.",
            429 => $"{host} is refusing requests because a rate limit or quota was reached. Wait a moment, or check your plan.",
            >= 500 => $"{host} is having problems right now ({(int)status}). Try again shortly.",
            _ => $"{host} refused the request ({(int)status}){Detail(body)}"
        };
    }

    // {"error":"..."} (Ollama), {"error":{"message":"..."}} (OpenAI), [{"error":{...}}] (Gemini)
    private static string Detail(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error)) return ".";
            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)) error = message;
            if (error.ValueKind != JsonValueKind.String) return ".";
            var text = error.GetString()!.Trim();
            return ": " + (text.Length > 200 ? text[..200] + "…" : text);
        }
        catch (JsonException)
        {
            return ".";
        }
    }
}
