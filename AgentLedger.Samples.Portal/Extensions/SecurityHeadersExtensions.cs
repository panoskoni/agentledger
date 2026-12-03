namespace AgentLedger.Samples.Portal.Extensions;

/// <summary>
/// Adds the browser security headers to every response of the portal.
/// </summary>
internal static class SecurityHeadersExtensions
{
    // The React app loads everything from the portal itself, with no inline script. MUI styles
    // through Emotion, which adds style elements at runtime, so styles alone allow 'unsafe-inline'.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "connect-src 'self'; font-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    /// <summary>
    /// Sets the Content Security Policy, <c>X-Content-Type-Options</c>, <c>X-Frame-Options</c> and
    /// <c>Referrer-Policy</c> on every response.
    /// </summary>
    /// <remarks>
    /// The headers are written when the response starts, so they replace any copy that a response
    /// forwarded from the refund agent brings along, and survive a middleware that clears the response.
    /// </remarks>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var response = context.Response;
            response.OnStarting(() =>
            {
                response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
                response.Headers.XContentTypeOptions = "nosniff";

                // Older browsers ignore frame-ancestors and only know this header.
                response.Headers.XFrameOptions = "DENY";
                response.Headers["Referrer-Policy"] = "no-referrer";

                return Task.CompletedTask;
            });

            await next(context);
        });
    }
}
