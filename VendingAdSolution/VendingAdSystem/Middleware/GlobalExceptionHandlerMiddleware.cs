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
                <title>Something went wrong · VendAD</title>
                <link rel="icon" href="/favicon.svg" type="image/svg+xml">
                <style>
                    @font-face { font-family: "Instrument Serif"; src: url("/fonts/instrument-serif-latin-400-normal.woff2") format("woff2"); font-display: swap; }
                    @font-face { font-family: "Instrument Sans"; src: url("/fonts/instrument-sans-latin-wght-normal.woff2") format("woff2"); font-weight: 400 700; font-display: swap; }
                    * { box-sizing: border-box; }
                    body { margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 24px; background: #f6f4ef; color: #17140f; font: 16px/1.6 "Instrument Sans", system-ui, sans-serif; }
                    main { width: min(560px, 100%); padding: 40px; background: #fff; border: 1px solid rgba(23, 20, 15, .09); border-radius: 22px; }
                    h1 { margin: 0 0 12px; font: 400 44px/1 "Instrument Serif", Georgia, serif; letter-spacing: -0.01em; }
                    p { margin: 0 0 12px; color: #4a453d; }
                    code { padding: 2px 8px; border-radius: 6px; background: #f2efe8; color: #17140f; font-size: 14px; }
                    a { display: inline-flex; align-items: center; height: 42px; margin-top: 12px; padding: 0 20px; border-radius: 999px; background: #17140f; color: #fff; font-weight: 600; text-decoration: none; }
                    a:focus-visible { outline: 2px solid #e0480f; outline-offset: 2px; }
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
