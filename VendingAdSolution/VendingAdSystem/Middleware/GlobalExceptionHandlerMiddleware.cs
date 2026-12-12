using System.Text.Encodings.Web;

namespace VendingAdSystem.Middleware;

public sealed class GlobalExceptionHandlerMiddleware
{
    private const string ErrorMessage = "Something went wrong. Please try again.";

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;

    public GlobalExceptionHandlerMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            var correlationId = ResolveCorrelationId(context);

            _logger.LogError(
                ex,
                "Unhandled exception for {Method} {Path}. CorrelationId: {CorrelationId}",
                context.Request.Method,
                context.Request.Path,
                correlationId);

            if (context.Response.HasStarted)
            {
                _logger.LogWarning(
                    "Cannot write error response because the response has already started. CorrelationId: {CorrelationId}",
                    correlationId);
                throw;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader] = correlationId;
            context.Response.Headers["Cache-Control"] = "no-store, no-cache";

            if (ShouldReturnJson(context.Request))
            {
                await WriteJsonResponseAsync(context, correlationId);
                return;
            }

            await WriteHtmlResponseAsync(context, correlationId);
        }
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        if (context.Items.TryGetValue(CorrelationIdMiddleware.CorrelationIdItemKey, out var itemValue) &&
            itemValue is string correlationId &&
            !string.IsNullOrWhiteSpace(correlationId))
        {
            return correlationId;
        }

        if (context.Request.Headers.TryGetValue(CorrelationIdMiddleware.CorrelationIdHeader, out var headerValue))
        {
            var incomingCorrelationId = headerValue.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(incomingCorrelationId))
                return incomingCorrelationId.Trim();
        }

        return context.TraceIdentifier;
    }

    private static bool ShouldReturnJson(HttpRequest request)
    {
        if (request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(request.ContentType) &&
            request.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (request.Headers.TryGetValue("X-Requested-With", out var requestedWith) &&
            requestedWith.Any(value => string.Equals(value, "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (request.Headers.TryGetValue("Accept", out var acceptValues) &&
            acceptValues.Any(value => value?.Contains("json", StringComparison.OrdinalIgnoreCase) == true))
        {
            return true;
        }

        return false;
    }

    private static Task WriteJsonResponseAsync(HttpContext context, string correlationId)
    {
        context.Response.ContentType = "application/json; charset=utf-8";

        return context.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = ErrorMessage,
            correlationId
        });
    }

    private static Task WriteHtmlResponseAsync(HttpContext context, string correlationId)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        var encodedCorrelationId = HtmlEncoder.Default.Encode(correlationId);

        return context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Something went wrong - VendAD</title>
                <link rel="icon" href="/favicon.svg" type="image/svg+xml">
                <style>
                    * { box-sizing: border-box; }
                    body { margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 24px 16px; background: #f4f5f7; color: #1a1f26; font: 14px/1.5 "Segoe UI", system-ui, -apple-system, Roboto, sans-serif; }
                    main { width: min(440px, 100%); padding: 20px; background: #fff; border: 1px solid #dfe3e8; border-radius: 8px; }
                    h1 { margin: 0 0 8px; font-size: 18px; font-weight: 650; }
                    p { margin: 0 0 10px; color: #5d6673; }
                    code { padding: 1px 6px; border: 1px solid #dfe3e8; border-radius: 4px; background: #fafbfc; color: #1a1f26; font: 13px Consolas, "Cascadia Mono", monospace; }
                    a { display: inline-flex; align-items: center; height: 34px; margin-top: 6px; padding: 0 14px; border-radius: 6px; background: #1d5fd1; color: #fff; font-weight: 600; text-decoration: none; }
                    a:hover { background: #174fb0; }
                    a:focus-visible { outline: 2px solid #1d5fd1; outline-offset: 2px; }
                </style>
            </head>
            <body>
                <main>
                    <h1>Something went wrong</h1>
                    <p>{{ErrorMessage}} If it keeps happening, send your administrator this reference.</p>
                    <p>Reference: <code>{{encodedCorrelationId}}</code></p>
                    <a href="/">Back to VendAD</a>
                </main>
            </body>
            </html>
            """);
    }
}
