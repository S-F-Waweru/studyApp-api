using StudyApp.Application.Events;
using StudyApp.Application.Repositories;
using StudyApp.Application.Scoping;
using StudyApp.Application.Storage;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;

namespace StudyApp.Application.Documents;

public class DocumentService : IDocumentService
{
    private readonly IDocumentRepository _repository;
    private readonly IFileStorage _storage;
    private readonly IEventPublisher _events;
    private readonly IScopeResolver _scopes;

    public DocumentService(IDocumentRepository repository, IFileStorage storage, IEventPublisher events, IScopeResolver scopes)
    {
        _repository = repository;
        _storage = storage;
        _events = events;
        _scopes = scopes;
    }

    public async Task<DocumentDto> UploadAsync(Guid scopeId, ScopeType scopeType, string filename, Stream content,
                                               string contentType, long sizeBytes)
    {
        // checked before the bytes hit the disk, so a rejected upload leaves nothing behind
        await _scopes.EnsureScopeAccessibleAsync(scopeId, scopeType);

        var id = Guid.NewGuid();
        filename = CleanFilename(filename);
        var storagePath = await _storage.SaveAsync("documents", StorageName(id, filename), content);

        var document = new Document
        {
            Id = id,
            ScopeId = scopeId,
            ScopeType = scopeType,
            Filename = filename,
            StoragePath = storagePath,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            IndexStatus = IndexStatus.Pending
        };
        await _repository.AddAsync(document);

        await _events.PublishAsync(new DomainEvent(
            EventType: DomainEventType.DocumentCreated,
            SourceId: document.Id,
            SourceType: SourceType.Document,
            ScopeId: document.ScopeId,
            ScopeType: document.ScopeType.ToString().ToLowerInvariant(),
            ContentRef: document.StoragePath, // Document content is a file — worker needs the path, not just the id
            Timestamp: DateTime.UtcNow
        ));

        return ToDto(document);
    }

    public async Task<IEnumerable<DocumentDto>> GetByScopeAsync(Guid scopeId, ScopeType scopeType)
    {
        var docs = await _repository.GetByScopeAsync(scopeId, scopeType);
        return docs.Select(ToDto);
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var document = await _repository.GetByIdAsync(id);
        if (document is null) return false;

        await _storage.DeleteAsync(document.StoragePath);
        await _repository.DeleteAsync(id);

        await _events.PublishAsync(new DomainEvent(
            EventType: DomainEventType.DocumentDeleted,
            SourceId: document.Id,
            SourceType: SourceType.Document,
            ScopeId: document.ScopeId,
            ScopeType: document.ScopeType.ToString().ToLowerInvariant(),
            ContentRef: null,
            Timestamp: DateTime.UtcNow
        ));
        return true;
    }

    public async Task<(Stream, string, string)?> GetContentAsync(Guid id)
    {
        var document = await _repository.GetByIdAsync(id);
        if (document is null) return null;

        var stream = await _storage.OpenReadAsync(document.StoragePath);
        var contentType = document.Filename.ToLowerInvariant() switch
        {
            var f when f.EndsWith(".pdf") => "application/pdf",
            var f when f.EndsWith(".png") => "image/png",
            var f when f.EndsWith(".jpg") || f.EndsWith(".jpeg") => "image/jpeg",
            var f when f.EndsWith(".txt") || f.EndsWith(".md") => "text/plain",
            var f when f.EndsWith(".docx") => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            var f when f.EndsWith(".xlsx") => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => "application/octet-stream"
        };
        return (stream, contentType, document.Filename);
    }

    public async Task<DocumentDto?> ReplaceAsync(Guid id, string filename, Stream content, string contentType, long sizeBytes)
    {
        var document = await _repository.GetByIdAsync(id);
        if (document is null) return null;

        filename = CleanFilename(filename);
        await _storage.DeleteAsync(document.StoragePath);
        document.StoragePath = await _storage.SaveAsync("documents", StorageName(document.Id, filename), content);
        document.Filename = filename;
        document.ContentType = contentType;
        document.SizeBytes = sizeBytes;
        document.ContentHash = null;     // force the worker to re-extract
        document.IndexStatus = IndexStatus.Pending;
        await _repository.UpdateAsync(document);

        await _events.PublishAsync(new DomainEvent(
            EventType: DomainEventType.DocumentUpdated,
            SourceId: document.Id,
            SourceType: SourceType.Document,
            ScopeId: document.ScopeId,
            ScopeType: document.ScopeType.ToString().ToLowerInvariant(),
            ContentRef: document.StoragePath,
            Timestamp: DateTime.UtcNow));

        return ToDto(document);
    }

    // The name comes from the client, so it is display text only: no directories, no control
    // characters, and short enough for the 300-character column with its extension intact.
    private static string CleanFilename(string filename)
    {
        var name = filename.Replace('\\', '/').Split('/')[^1];
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) return "document";
        if (name.Length <= 300) return name;

        var extension = Path.GetExtension(name);
        return extension.Length is 0 or > 20 ? name[..300] : name[..(300 - extension.Length)] + extension;
    }

    // on disk a file is only its id plus a plain extension, never the client's name
    private static string StorageName(Guid id, string filename)
    {
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        return extension.Length is > 1 and <= 10 && extension[1..].All(char.IsAsciiLetterOrDigit)
            ? $"{id}{extension}"
            : id.ToString();
    }

    private static DocumentDto ToDto(Document d) =>
        new(d.Id, d.ScopeId, d.ScopeType, d.Filename, d.CreatedAt, d.ContentType,
            d.IndexStatus, d.ChunkCount, d.PageCount, d.ExtractionError, d.IndexedAt);
}
