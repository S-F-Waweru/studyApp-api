using StudyApp.Domain.Enums;

namespace StudyApp.Application.Scribbles;

public interface IScribbleService
{
    Task<ScribbleDto> CreateAsync(CreateScribbleRequest request);
    Task<ScribbleDto?> GetByIdAsync(Guid id);
    Task<IEnumerable<ScribbleDto>> GetByScopeAsync(Guid scopeId, ScopeType scopeType);
    Task<bool> UpdateAsync(Guid id, UpdateScribbleRequest request);
    Task<bool> DeleteAsync(Guid id);
    Task<bool> LinkToNoteAsync(Guid scribbleId, Guid noteId); // false = note or scribble not found
    Task UnlinkFromNoteAsync(Guid scribbleId, Guid noteId);
}
