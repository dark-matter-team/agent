using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Roadmap.Api.V1;

/// <summary>
/// Rejects /v1 calls without the shared X-Api-Key with 401, before the body is even read.
/// /health stays open for the Azure probes.
/// </summary>
public sealed class ApiKeyMiddleware(RequestDelegate next, IOptions<ServiceOptions> options)
{
    public const string HeaderName = "X-Api-Key";

    public async Task InvokeAsync(HttpContext context)
    {
        var sent = Encoding.UTF8.GetBytes(context.Request.Headers[HeaderName].ToString());
        var expected = Encoding.UTF8.GetBytes(options.Value.ApiKey);

        // Constant-time comparison, so the key cannot be guessed from response times.
        if (sent.Length == 0 || !CryptographicOperations.FixedTimeEquals(sent, expected))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new ErrorResponse("Invalid or missing API key."));
            return;
        }

        await next(context);
    }
}
