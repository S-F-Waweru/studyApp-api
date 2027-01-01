using StudyApp.Application.Common;
using StudyApp.Application.Folders;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;

namespace StudyApp.Application.Folders;

public class FolderService : IFolderService
{
    private readonly IFolderRepository _repository;
    private readonly IWorkrepository _workspaces;

    public FolderService(IFolderRepository repository, IWorkrepository workspaces) {
        _repository = repository;
        _workspaces = workspaces;
    }
    public async Task<FolderDto> CreateAsync(CreateFolderRequest request)
    {
        // both lookups go through the ownership filter
        if (await _workspaces.GetByIdAsync(request.WorkspaceId) is null)
            throw new ResourceNotFoundException($"Workspace {request.WorkspaceId} not found.");

        // the parent must live in the same workspace: the descendant CTEs walk ParentFolderId
        // without an owner check, so a cross-workspace parent would leak folders between users
        if (request.ParentFolderId is { } parentId &&
            (await _repository.GetByIdAsync(parentId) is not { } parent || parent.WorkspaceId != request.WorkspaceId))
            throw new ResourceNotFoundException($"Parent folder {parentId} not found in workspace {request.WorkspaceId}.");

        var folder = new Folder
        {
            WorkspaceId = request.WorkspaceId,
            ParentFolderId = request.ParentFolderId,
            Name = request.Name
        };

       await _repository.AddAsync(folder);
        return ToDto(folder);
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var folder = await GetByIdAsync(id);
        if (folder is null) return false;

        await _repository.DeleteAsync(id);
        return true;
    }

    public async Task<FolderDto?> GetByIdAsync(Guid id)
    {
        var folder = await _repository.GetByIdAsync(id);
        if (folder is null) return null;

        return ToDto(folder);

    }

    public async Task<IEnumerable<FolderDto>> GetChildrenAsync(Guid? parentFolderId, Guid workspaceId)
    {
        var folders = await _repository.GetChildrenAsync(parentFolderId, workspaceId);
        return folders.Select(ToDto);

    }

    // This is what Chat/summarization at this folder level will call
    // to know which scope_ids to include when aggregating downward.
    public async Task<IEnumerable<Guid>> GetDescendantScopeIdsAsync(Guid folderId)
    {
        // the CTE is raw SQL and skips the ownership filter, so check access with a filtered lookup first
        if (await _repository.GetByIdAsync(folderId) is null)
            throw new ResourceNotFoundException($"Folder {folderId} not found.");

        return await _repository.GetDescendantIdsAsync(folderId);
    }

    public async Task<bool> UpdateAsync(Guid id, UpdateFolderRequest request)
    {
        var folder = await _repository.GetByIdAsync(id);
        if (folder is null) return false;

        folder.Name = request.Name;

        await _repository.UpdateAsync(folder);
        return true;
    }

    private static FolderDto ToDto(Folder f) => new(f.Id, f.WorkspaceId, f.ParentFolderId, f.Name, f.CreatedAt);

}
