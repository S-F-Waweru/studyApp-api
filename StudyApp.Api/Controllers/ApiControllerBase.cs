using Microsoft.AspNetCore.Mvc;
using StudyApp.Application.Common;

namespace StudyApp.Api.Controllers;

[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    // 204 must have no body (the Angular contract says so, and Kestrel refuses to write one),
    // so it short-circuits to NoContent instead of wrapping the payload in the envelope
    protected IActionResult Success<T>(T data, int statusCode = 200) =>
        statusCode == StatusCodes.Status204NoContent
            ? NoContent()
            : StatusCode(statusCode, ApiResponse<T>.Success(data, statusCode));

    protected IActionResult Fail(int statusCode, string message) =>
        StatusCode(statusCode, ApiResponse<object>.Fail(statusCode, message));
}
