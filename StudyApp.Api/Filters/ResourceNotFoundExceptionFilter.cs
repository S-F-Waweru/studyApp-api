using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using StudyApp.Application.Common;

namespace StudyApp.Api.Filters;

// Services throw ResourceNotFoundException when a request references something the caller
// cannot see (missing or owned by someone else). One place turns that into the standard 404
// envelope, so controllers don't each need a try/catch.
public sealed class ResourceNotFoundExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not ResourceNotFoundException ex) return;

        context.Result = new NotFoundObjectResult(ApiResponse<object>.Fail(404, ex.Message));
        context.ExceptionHandled = true;
    }
}
