using StudyApp.Application.Storage;

namespace StudyApp.Infrastructure.Storage;

public class LocalFileStorage : IFileStorage
{
    private readonly string _rootPath;

    public LocalFileStorage(string rootPath)
    {
        _rootPath = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_rootPath);
    }

    // Every path goes through here. Separators are normalised because rows written on Windows
    // contain a backslash, which is an ordinary file name character on Linux; the root check means no
    // stored or supplied path can reach outside the storage folder.
    private string Resolve(string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, relativePath.Replace('\\', '/')));
        if (!fullPath.StartsWith(_rootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("The storage path is outside the storage root.");
        return fullPath;
    }

    public async Task<string> SaveAsync(string relativeFolder, string filename, Stream content)
    {
        var relativePath = $"{relativeFolder}/{filename}";
        var fullPath = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using var fileStream = File.Create(fullPath);
        await content.CopyToAsync(fileStream);

        return relativePath;
    }

    public Task<Stream> OpenReadAsync(string relativePath) =>
        Task.FromResult<Stream>(File.OpenRead(Resolve(relativePath)));

    public Task DeleteAsync(string relativePath)
    {
        var fullPath = Resolve(relativePath);
        if (File.Exists(fullPath)) File.Delete(fullPath);
        return Task.CompletedTask;
    }
}
