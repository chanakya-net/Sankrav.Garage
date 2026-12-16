using ErrorOr;
using Microsoft.AspNetCore.Mvc;

namespace Sankrav.Garage.Api.Errors;

public static class ErrorOrActionResultExtensions
{
    public static IActionResult ToActionResult<T>(
        this ErrorOr<T> result,
        ControllerBase controller,
        int successStatusCode = StatusCodes.Status200OK)
    {
        ArgumentNullException.ThrowIfNull(controller);

        if (!result.IsError)
        {
            if (typeof(T) == typeof(Success))
            {
                return successStatusCode == StatusCodes.Status204NoContent
                    ? controller.NoContent()
                    : controller.StatusCode(successStatusCode);
            }

            return controller.StatusCode(successStatusCode, result.Value);
        }

        return ToProblemResult(result.Errors, controller);
    }

    public static IActionResult ToProblemResult(IReadOnlyList<Error> errors, ControllerBase controller)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(controller);

        var traceId = SafeTraceId.Resolve(controller.HttpContext);
        var primary = errors.Count > 0 ? errors[0] : Error.Unexpected();
        var status = MapStatusCode(primary);

        IReadOnlyList<PublicFieldError>? fieldErrors = primary.Type == ErrorType.Validation
            ? errors.Select(e => new PublicFieldError(e.Code, e.Description)).ToArray()
            : null;

        var payload = new PublicError(status, primary.Code, primary.Description, traceId, fieldErrors);
        return new ObjectResult(payload)
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" },
        };
    }

    private static int MapStatusCode(Error error) =>
        error.NumericType == StatusCodes.Status429TooManyRequests
            ? StatusCodes.Status429TooManyRequests
            : error.Type switch
            {
                ErrorType.Validation => StatusCodes.Status400BadRequest,
                ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
                ErrorType.Forbidden => StatusCodes.Status403Forbidden,
                ErrorType.NotFound => StatusCodes.Status404NotFound,
                ErrorType.Conflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status500InternalServerError,
            };
}
