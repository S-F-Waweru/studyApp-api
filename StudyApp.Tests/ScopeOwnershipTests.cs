using StudyApp.Application.Common;
using StudyApp.Application.Folders;
using StudyApp.Application.Notes;
using StudyApp.Application.Scoping;
using StudyApp.Application.Scribbles;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;
using StudyApp.Infrastructure.Persistence;
using StudyApp.Infrastructure.Repositories;

namespace StudyApp.Tests;

// The create/link paths must refuse ids that belong to someone else; otherwise a user could
// file content into another user's folder and have it retrieved in that user's chats.
public class ScopeOwnershipTests
{
    private readonly TestDatabase _db = new();
    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();

    private async Task<(Workspace Workspace, Folder Folder, Note Note)> SeedAliceAsync()
    {
        await using var ctx = _db.As(_alice);
        var workspace = new Workspace { Name = "Alice's" };
        var folder = new Folder { WorkspaceId = workspace.Id, Name = "Biology" };
        var note = new Note { ScopeId = folder.Id, ScopeType = ScopeType.Folder, Title = "Cells" };
        ctx.AddRange(workspace, folder, note);
        await ctx.SaveChangesAsync();
        return (workspace, folder, note);
    }

    private static ScopeResolver Resolver(AppDbContext ctx) => new(
        new WorkspaceRepository(ctx), new FolderRepository(ctx), new DocumentRepository(ctx),
        new NoteRepository(ctx), new ScribbleRepository(ctx), new NoteScribbleLinkRepository(ctx));

    [Fact]
    public async Task Creating_a_note_in_someone_elses_folder_is_rejected()
    {
        var (_, folder, _) = await SeedAliceAsync();

        await using var bob = _db.As(_bob);
        var notes = new NoteService(new NoteRepository(bob), new NullEventPublisher(), Resolver(bob));

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            notes.CreateAsync(new CreateNoteRequest(folder.Id, ScopeType.Folder, "Injected", "")));
    }

    [Fact]
    public async Task Creating_a_note_in_your_own_folder_works()
    {
        var (_, folder, _) = await SeedAliceAsync();

        await using var alice = _db.As(_alice);
        var notes = new NoteService(new NoteRepository(alice), new NullEventPublisher(), Resolver(alice));

        var created = await notes.CreateAsync(new CreateNoteRequest(folder.Id, ScopeType.Folder, "Mitosis", ""));
        Assert.Equal(folder.Id, created.ScopeId);
    }

    [Fact]
    public async Task Creating_a_folder_in_someone_elses_workspace_is_rejected()
    {
        var (workspace, _, _) = await SeedAliceAsync();

        await using var bob = _db.As(_bob);
        var folders = new FolderService(new FolderRepository(bob), new WorkspaceRepository(bob));

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            folders.CreateAsync(new CreateFolderRequest(workspace.Id, null, "Injected")));
    }

    [Fact]
    public async Task A_folder_parent_must_be_in_the_same_workspace()
    {
        var (_, aliceFolder, _) = await SeedAliceAsync();

        // Bob owns a workspace but tries to hang a folder under Alice's folder
        Guid bobWorkspaceId;
        await using (var bob = _db.As(_bob))
        {
            var ws = new Workspace { Name = "Bob's" };
            bob.Add(ws);
            await bob.SaveChangesAsync();
            bobWorkspaceId = ws.Id;
        }

        await using var ctx = _db.As(_bob);
        var folders = new FolderService(new FolderRepository(ctx), new WorkspaceRepository(ctx));

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            folders.CreateAsync(new CreateFolderRequest(bobWorkspaceId, aliceFolder.Id, "Child")));
    }

    [Fact]
    public async Task Linking_to_someone_elses_note_is_rejected()
    {
        var (_, _, aliceNote) = await SeedAliceAsync();

        await using var bob = _db.As(_bob);
        var ws = new Workspace { Name = "Bob's" };
        var scribble = new Scribble { ScopeId = ws.Id, ScopeType = ScopeType.Workspace, Title = "Mine" };
        bob.AddRange(ws, scribble);
        await bob.SaveChangesAsync();

        var scribbles = new ScribbleService(new ScribbleRepository(bob), new NoteScribbleLinkRepository(bob),
            new NullEventPublisher(), Resolver(bob), new NoteRepository(bob));

        Assert.False(await scribbles.LinkToNoteAsync(scribble.Id, aliceNote.Id));
    }

    [Fact]
    public async Task Chat_targets_owned_by_someone_else_resolve_to_nothing()
    {
        var (workspace, _, note) = await SeedAliceAsync();

        await using var bob = _db.As(_bob);
        var resolver = Resolver(bob);
        var targets = new List<ScopeTarget>
        {
            new(ChatScopeType.Workspace, workspace.Id),
            new(ChatScopeType.Note, note.Id)
        };

        var filter = await resolver.ResolveAsync(targets);
        Assert.Empty(filter.WorkspaceIds);
        Assert.Empty(filter.NoteIds);

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ValidateTargetsAsync(targets));
    }

    [Fact]
    public async Task Descendants_of_another_users_folder_are_not_found()
    {
        var (_, folder, _) = await SeedAliceAsync();

        await using var bob = _db.As(Guid.NewGuid());
        var folders = new FolderService(new FolderRepository(bob), new WorkspaceRepository(bob));

        await Assert.ThrowsAsync<ResourceNotFoundException>(() => folders.GetDescendantScopeIdsAsync(folder.Id));
    }
}
