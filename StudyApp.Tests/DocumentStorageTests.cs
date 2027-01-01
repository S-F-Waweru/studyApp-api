using System.Text;
using StudyApp.Application.Documents;
using StudyApp.Application.Scoping;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;
using StudyApp.Infrastructure.Repositories;
using StudyApp.Infrastructure.Storage;

namespace StudyApp.Tests;

public sealed class DocumentStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"studyapp-tests-{Guid.NewGuid():N}");
    private readonly TestDatabase _db = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static MemoryStream Bytes(string text = "hello") => new(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("../../evil.txt", "evil.txt", ".txt")]
    [InlineData(@"..\..\evil.txt", "evil.txt", ".txt")]
    [InlineData("/etc/passwd", "passwd", "")]
    [InlineData("Week 1 notes.PDF", "Week 1 notes.PDF", ".pdf")]
    public async Task Client_file_names_never_shape_the_storage_path(string sent, string shown, string extension)
    {
        var user = Guid.NewGuid();
        await using var ctx = _db.As(user);
        var workspace = new Workspace { Name = "Biology" };
        ctx.Workspaces.Add(workspace);
        await ctx.SaveChangesAsync();

        var storage = new LocalFileStorage(_root);
        var scopes = new ScopeResolver(new WorkspaceRepository(ctx), new FolderRepository(ctx), new DocumentRepository(ctx),
            new NoteRepository(ctx), new ScribbleRepository(ctx), new NoteScribbleLinkRepository(ctx));
        var service = new DocumentService(new DocumentRepository(ctx), storage, new NullEventPublisher(), scopes);

        var created = await service.UploadAsync(workspace.Id, ScopeType.Workspace, sent, Bytes(), "text/plain", 5);

        Assert.Equal(shown, created.Filename);
        Assert.Equal($"documents/{created.Id}{extension}", ctx.Documents.Single().StoragePath);
        Assert.True(File.Exists(Path.Combine(_root, "documents", $"{created.Id}{extension}")));
    }

    [Fact]
    public async Task Storage_refuses_paths_outside_its_root()
    {
        var storage = new LocalFileStorage(_root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.SaveAsync("documents", "../../evil.txt", Bytes()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.DeleteAsync("../evil.txt"));
    }

    [Fact]
    public async Task Paths_stored_on_Windows_still_open()
    {
        var storage = new LocalFileStorage(_root);
        await storage.SaveAsync("documents", "a.txt", Bytes());

        await using var stream = await storage.OpenReadAsync(@"documents\a.txt");
        Assert.Equal("hello", await new StreamReader(stream).ReadToEndAsync());
    }
}
