---
title: "File storage"
description: "IFileStorage and LocalFileStorage line by line, how uploads and extracted images are laid out on disk, and the upload path-handling issue to fix."
sidebar:
  order: 5
---

## The port

```csharp
// StudyApp.Application/Storage/IFileStorage.cs
public interface IFileStorage
{
    Task<string> SaveAsync(string relativeFolder, string filename, Stream content);  // returns relative path
    Task<Stream> OpenReadAsync(string relativePath);
    Task DeleteAsync(string relativePath);
}
```

Callers only ever see **relative paths** (`documents/{id}_report.pdf`), and the database stores
those. Moving to S3 or Azure Blob means one new implementation in which the relative path
becomes the object key. No caller or row changes.

## `LocalFileStorage`

`StudyApp.Infrastructure/Storage/LocalFileStorage.cs`

```csharp
public class LocalFileStorage : IFileStorage
{
    private readonly string _rootPath;

    public LocalFileStorage(string rootPath)
    {
        _rootPath = rootPath;
        Directory.CreateDirectory(_rootPath);          // no-op if it exists
    }

    public async Task<string> SaveAsync(string relativeFolder, string filename, Stream content)
    {
        var folder = Path.Combine(_rootPath, relativeFolder);
        Directory.CreateDirectory(folder);

        var relativePath = Path.Combine(relativeFolder, filename);
        var fullPath = Path.Combine(_rootPath, relativePath);

        await using var fileStream = File.Create(fullPath);   // overwrites if present
        await content.CopyToAsync(fileStream);

        return relativePath;
    }

    public Task<Stream> OpenReadAsync(string relativePath) =>
        Task.FromResult<Stream>(File.OpenRead(Path.Combine(_rootPath, relativePath)));

    public Task DeleteAsync(string relativePath)
    {
        var fullPath = Path.Combine(_rootPath, relativePath);
        if (File.Exists(fullPath)) File.Delete(fullPath);
        return Task.CompletedTask;
    }
}
```

Registered as a singleton with root `<ContentRoot>/files` (`StudyApp.Api/files/` locally,
`/app/files` in the container, bind-mounted by docker-compose so uploads survive rebuilds).

## Layout on disk

```text
files/
├── documents/
│   └── 3f1c…-…_k8s-handbook.pdf          # DocumentService: "{documentId}_{originalFilename}"
└── images/
    ├── document/
    │   └── 3f1c…_A1B2C3D4E5F6.png        # worker: "{sourceId:N}_{contentHash[..12]}.png"
    └── scribble/
        └── 9a0b…_0F1E2D3C4B5A.png
```

- `Path.Combine` uses the OS separator, so on Windows the stored `StoragePath` contains `\`.
  The worker normalises image paths to `/`, but document paths aren't normalised. A database
  created on Windows and moved to a Linux container would store `documents\…` paths that Linux
  treats as a single file name. Normalising in `SaveAsync` would fix it.
- `OpenReadAsync` returns a `FileStream`. The caller disposes it (`File(stream, …)` in the
  controller does so after sending the response).

:::caution[Security: untrusted file names]
`DocumentsController` passes `IFormFile.FileName`, a value **chosen by the client**, through to
`SaveAsync("documents", $"{id}_{filename}", …)`. Microsoft's guidance is never to use it as a path
without sanitising it. A name containing `..\` segments or directory separators can produce a
path outside `files/documents` (on Windows, path normalisation resolves `..` segments lexically).
Also, the same name is echoed back in `Content-Disposition` downloads.

Fix: sanitise before use, for example
`var safe = Path.GetFileName(filename)` plus replacing `Path.GetInvalidFileNameChars()`, and as a
second check verify that `Path.GetFullPath(fullPath)` starts with `Path.GetFullPath(_rootPath)`
inside `LocalFileStorage`. Also add an upload size limit (`[RequestSizeLimit]`) and an allow-list
of extensions.
:::

## Orphaned files

| Event | Upload file | Extracted images |
|---|---|---|
| Document deleted | ✅ deleted | ❌ remain in `files/images/document/` |
| Workspace / folder deleted | ❌ remain | ❌ remain |
| Re-index | n/a | same name → overwritten; images that are no longer extracted remain |

A periodic sweep that deletes files whose `StoragePath`/`ImagePath` isn't referenced in the
database would reclaim the space.
