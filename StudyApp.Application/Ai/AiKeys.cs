namespace StudyApp.Application.Ai;

public static class AiKeys
{
    // A stored key belongs to the provider it was entered for; never send it to a different host.
    public static string? ForHost(string? storedKey, string storedBaseUrl, string newBaseUrl) =>
        Uri.TryCreate(storedBaseUrl, UriKind.Absolute, out var stored)
        && Uri.TryCreate(newBaseUrl.Trim(), UriKind.Absolute, out var requested)
        && Uri.Compare(stored, requested, UriComponents.SchemeAndServer, UriFormat.Unescaped,
            StringComparison.OrdinalIgnoreCase) == 0
            ? storedKey
            : null;
}
