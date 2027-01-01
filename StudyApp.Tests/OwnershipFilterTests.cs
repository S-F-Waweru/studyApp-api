using Microsoft.EntityFrameworkCore;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;
using StudyApp.Infrastructure.Persistence;

namespace StudyApp.Tests;

public class OwnershipFilterTests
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

    [Fact]
    public async Task New_rows_are_stamped_with_their_creator()
    {
        var (workspace, _, note) = await SeedAliceAsync();

        await using var ctx = _db.AsSystem();
        Assert.Equal(_alice, (await ctx.Workspaces.SingleAsync(w => w.Id == workspace.Id)).OwnerUserId);
        Assert.Equal(_alice, (await ctx.Notes.SingleAsync(n => n.Id == note.Id)).OwnerUserId);
    }

    [Fact]
    public async Task Users_only_see_their_own_rows()
    {
        var (workspace, folder, note) = await SeedAliceAsync();

        await using (var bob = _db.As(_bob))
        {
            Assert.Empty(await bob.Workspaces.ToListAsync());
            Assert.Null(await bob.Workspaces.FindAsync(workspace.Id));
            Assert.Null(await bob.Notes.FindAsync(note.Id));
            Assert.Null(await bob.Folders.FindAsync(folder.Id)); // folders follow their workspace
        }

        await using var alice = _db.As(_alice);
        Assert.NotNull(await alice.Workspaces.FindAsync(workspace.Id));
        Assert.NotNull(await alice.Folders.FindAsync(folder.Id));
    }

    [Fact]
    public async Task Note_scribble_links_follow_their_note()
    {
        var (_, folder, note) = await SeedAliceAsync();
        await using (var alice = _db.As(_alice))
        {
            var scribble = new Scribble { ScopeId = folder.Id, ScopeType = ScopeType.Folder, Title = "Sketch" };
            alice.Add(scribble);
            alice.Add(new NoteScribbleLink { NoteId = note.Id, ScribbleId = scribble.Id });
            await alice.SaveChangesAsync();
        }

        await using var bob = _db.As(_bob);
        Assert.Empty(await bob.NoteScribbleLinks.ToListAsync());
    }

    [Fact]
    public async Task Http_request_without_a_user_sees_nothing()
    {
        await SeedAliceAsync();

        await using var anonymous = _db.As(TestCurrentUser.Anonymous());
        Assert.Empty(await anonymous.Workspaces.ToListAsync());
        Assert.Empty(await anonymous.Notes.ToListAsync());
    }

    [Fact]
    public async Task System_context_sees_every_users_rows()
    {
        await SeedAliceAsync();
        await using (var bob = _db.As(_bob))
        {
            bob.Add(new Workspace { Name = "Bob's" });
            await bob.SaveChangesAsync();
        }

        await using var system = _db.AsSystem();
        Assert.Equal(2, await system.Workspaces.CountAsync());
    }

    [Fact]
    public async Task Bypass_shows_everything_only_while_suspended()
    {
        await SeedAliceAsync();

        await using var bob = _db.As(_bob);
        var bypass = new OwnershipFilterBypass(bob);

        using (bypass.Suspend())
            Assert.Single(await bob.Workspaces.ToListAsync());

        Assert.Empty(await bob.Workspaces.ToListAsync());
    }

    [Fact]
    public async Task Explicit_owner_is_not_overwritten_on_insert()
    {
        await using (var system = _db.AsSystem())
        {
            system.Add(new Workspace { Name = "Imported", OwnerUserId = _bob });
            await system.SaveChangesAsync();
        }

        await using var bob = _db.As(_bob);
        Assert.Single(await bob.Workspaces.ToListAsync());
    }
}
