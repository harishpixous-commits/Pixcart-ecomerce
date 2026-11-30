using System.Text.Json;
using Utils;

namespace API.Middleware;

/// <summary>
/// Turns errors into the API's error shape: {"error": {"code", "message", "fields"}}. Expected failures
/// (<see cref="AppException"/>) keep their status and code; anything else is logged and answered with 500 "server_error"
/// (no internal details are sent).
/// </summary>
public class ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (AppException e)
        {
            await Write(ctx, e.StatusCode, e.Code, e.Message, e.Fields);
        }
        catch (MySqlConnector.MySqlException e) when (e.Number == 1062)
        {
            // Two requests creating the same row at the same moment (a double tap): the second finds it already there.
            await Write(ctx, 409, "already_done", "That was just done by another request. Please refresh and check.", null);
        }
        catch (MySqlConnector.MySqlException e) when (e.Number is 1264 or 1265 or 1366 or 1406 or 1292 or 1690 or 3155)
        {
            // a number or text too big (or the wrong shape) for its column: the caller's value, not a server fault
            await Write(ctx, 422, "validation_error", "One of the values is out of range or too long", null);
        }
        catch (OverflowException)
        {
            await Write(ctx, 422, "validation_error", "One of the numbers is too large", null);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            // the browser went away
        }
        catch (BadHttpRequestException e)
        {
            await Write(ctx, e.StatusCode, "bad_request", "The request could not be read", null);
        }
        catch (Exception) when (!ctx.Request.HasFormContentType && TakesAFile(ctx))
        {
            // an upload route was sent something other than a file form: the caller's mistake, not a server fault
            await Write(ctx, 415, "unsupported_media_type", "Send the file as a form upload", null);
        }
        catch (Exception e)
        {
            log.LogError(e, "Unhandled error on {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
            await Write(ctx, 500, "server_error", "Something went wrong. Please try again.", null);
        }
    }

    /// <summary>True for a file-upload route (it has an IFormFile parameter).</summary>
    private static bool TakesAFile(HttpContext ctx) =>
        ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()?.Parameters
            .Any(p => p.ParameterType == typeof(IFormFile)) == true;

    public static async Task Write(HttpContext ctx, int status, string code, string message, IDictionary<string, string>? fields)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.Clear();
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        var body = new { error = new { code, message, fields = fields ?? new Dictionary<string, string>() } };
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(body, JsonHelper.Options));
    }
}
