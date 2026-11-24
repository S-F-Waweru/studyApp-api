namespace StudyApp.Application.Common;

// Thrown when a request references something the caller cannot see — either it does not
// exist or it belongs to another user. Both map to the same 404 so ids cannot be probed.
// Translated to an ApiResponse 404 by the Api's exception filter.
public class ResourceNotFoundException : Exception
{
    public ResourceNotFoundException(string message) : base(message) { }
}
