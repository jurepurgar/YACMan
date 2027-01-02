using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace YACMan.App.Mcp;

internal sealed record McpAuthorizationRequest(string RedirectUri, string VerificationCode);

/// <summary>
/// Minimal in-memory OAuth authorization server for local public clients: authorization code with PKCE,
/// where the user authenticates a request by approving it in YACMan.
/// </summary>
internal sealed class McpAuthorizationServer(string issuer,
    Func<McpAuthorizationRequest, CancellationToken, Task<bool>> approve, TimeProvider time) : IDisposable
{
    public const string ClientId = "yacman";
    public const string ResourceMetadataPath = "/.well-known/oauth-protected-resource";
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(8);

    private const string AuthorizationMetadataPath = "/.well-known/oauth-authorization-server";
    private const string AuthorizePath = "/authorize";
    private const string StatusPath = "/authorize/status";
    private const string TokenPath = "/token";
    private const int MaximumPendingRequests = 3;
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, PendingAuthorization> pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AuthorizationCode> codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> tokens = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource shutdown = new();

    private string Resource => $"{issuer}/mcp";

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ResourceMetadataPath, ResourceMetadata);
        endpoints.MapGet($"{ResourceMetadataPath}/mcp", ResourceMetadata);
        endpoints.MapGet(AuthorizationMetadataPath, AuthorizationMetadata);
        endpoints.MapGet(AuthorizePath, Authorize);
        endpoints.MapGet(StatusPath, Status);
        // Cast so the returned result is written; a plain RequestDelegate would discard it.
        endpoints.MapPost(TokenPath, (Delegate)TokenAsync);
    }

    public bool IsValidToken(string token) =>
        tokens.TryGetValue(token, out DateTimeOffset expires) && expires > time.GetUtcNow();

    // Closes pending approval prompts. Codes and tokens are discarded with this instance.
    public void Dispose() => shutdown.Cancel();

    private IResult ResourceMetadata() => Results.Json(new
    {
        resource = Resource,
        authorization_servers = new[] { issuer },
        bearer_methods_supported = new[] { "header" }
    });

    private IResult AuthorizationMetadata() => Results.Json(new
    {
        issuer,
        authorization_endpoint = issuer + AuthorizePath,
        token_endpoint = issuer + TokenPath,
        response_types_supported = new[] { "code" },
        grant_types_supported = new[] { "authorization_code" },
        code_challenge_methods_supported = new[] { "S256" },
        token_endpoint_auth_methods_supported = new[] { "none" },
        authorization_response_iss_parameter_supported = true
    });

    private IResult Authorize(HttpContext context)
    {
        IQueryCollection query = context.Request.Query;
        // Without a known client and a local redirect address the error must not be redirected.
        if (Single(query["client_id"]) != ClientId)
        {
            return Page(context, "Unknown client", $"Configure the MCP client to use the client ID \"{ClientId}\".",
                StatusCodes.Status400BadRequest);
        }
        if (Single(query["redirect_uri"]) is not { } redirectUri || !IsAllowedRedirect(redirectUri))
        {
            return Page(context, "Redirect address not allowed",
                "Only http://127.0.0.1 redirect addresses with a port of 1024 or higher are allowed.",
                StatusCodes.Status400BadRequest);
        }

        string? state = Single(query["state"]);
        if (Single(query["response_type"]) != "code")
        {
            return RedirectError(redirectUri, state, "unsupported_response_type");
        }
        if (Single(query["code_challenge"]) is not { Length: 43 } challenge || Single(query["code_challenge_method"]) != "S256")
        {
            return RedirectError(redirectUri, state, "invalid_request");
        }
        if (!IsExpectedResource(query["resource"]))
        {
            return RedirectError(redirectUri, state, "invalid_target");
        }

        string id = CreateSecret();
        McpAuthorizationRequest request = new(redirectUri, RandomNumberGenerator.GetInt32(1_000_000).ToString("D6"));
        lock (gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            foreach ((string key, PendingAuthorization value) in pending)
            {
                if (value.Expires <= now)
                {
                    pending.TryRemove(key, out _);
                }
            }
            if (pending.Count >= MaximumPendingRequests)
            {
                return RedirectError(redirectUri, state, "temporarily_unavailable");
            }
            pending[id] = new(request, state, challenge, now + ApprovalTimeout,
                DecideAsync(request, shutdown.Token));
        }
        return WaitingPage(context, id, request.VerificationCode);
    }

    private async Task<bool> DecideAsync(McpAuthorizationRequest request, CancellationToken stopped)
    {
        using CancellationTokenSource timeout = new(ApprovalTimeout, time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(stopped, timeout.Token);
        try
        {
            await Task.Yield();
            return await approve(request, linked.Token) && !linked.IsCancellationRequested;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    private IResult Status(HttpContext context)
    {
        lock (gate)
        {
            if (Single(context.Request.Query["id"]) is not { } id || !pending.TryGetValue(id, out PendingAuthorization? authorization))
            {
                return Page(context, "Request not found", "The request expired or was already completed. Start the connection again.",
                    StatusCodes.Status400BadRequest);
            }
            if (authorization.Expires <= time.GetUtcNow())
            {
                pending.TryRemove(id, out _);
                return Page(context, "Request not found", "The request expired or was already completed. Start the connection again.",
                    StatusCodes.Status400BadRequest);
            }
            if (!authorization.Decision.IsCompleted)
            {
                return WaitingPage(context, id, authorization.Request.VerificationCode);
            }

            pending.TryRemove(id, out _);
            if (!authorization.Decision.IsCompletedSuccessfully || !authorization.Decision.Result)
            {
                return RedirectError(authorization.Request.RedirectUri, authorization.State, "access_denied");
            }
            string code = CreateSecret();
            codes[code] = new(authorization.Request.RedirectUri, authorization.Challenge, time.GetUtcNow() + CodeLifetime);
            return Redirect(authorization.Request.RedirectUri, authorization.State, "code", code);
        }
    }

    private async Task<IResult> TokenAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.HasFormContentType)
        {
            return TokenError("invalid_request");
        }
        IFormCollection form = await context.Request.ReadFormAsync(context.RequestAborted);
        if (Single(form["grant_type"]) != "authorization_code")
        {
            return TokenError("unsupported_grant_type");
        }
        if (Single(form["client_id"]) != ClientId)
        {
            return TokenError("invalid_client");
        }
        if (!IsExpectedResource(form["resource"]))
        {
            return TokenError("invalid_target");
        }

        lock (gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            // Removing the code first makes it single use, even when the exchange fails.
            if (Single(form["code"]) is not { } code || !codes.TryRemove(code, out AuthorizationCode? grant) ||
                grant.Expires <= now || Single(form["redirect_uri"]) != grant.RedirectUri ||
                Single(form["code_verifier"]) is not { } verifier || !MatchesChallenge(verifier, grant.Challenge))
            {
                return TokenError("invalid_grant");
            }

            foreach ((string key, DateTimeOffset expires) in tokens)
            {
                if (expires <= now)
                {
                    tokens.TryRemove(key, out _);
                }
            }
            string token = CreateSecret();
            tokens[token] = now + TokenLifetime;
            return Results.Json(new
            {
                access_token = token,
                token_type = "Bearer",
                expires_in = (int)TokenLifetime.TotalSeconds
            });
        }
    }

    private static IResult TokenError(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);

    private static string CreateSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string? Single(StringValues values) => values.Count == 1 ? values[0] : null;

    private bool IsExpectedResource(StringValues values) =>
        values.Count == 0 || string.Equals(Single(values)?.TrimEnd('/'), Resource, StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedRedirect(string redirectUri) =>
        redirectUri.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) &&
        Uri.TryCreate(redirectUri, UriKind.Absolute, out Uri? uri) &&
        uri.Host == "127.0.0.1" && uri.Port >= 1024 && uri.UserInfo.Length == 0 && !redirectUri.Contains('#');

    private static bool MatchesChallenge(string verifier, string challenge)
    {
        if (verifier.Length is < 43 or > 128 ||
            verifier.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '.' or '_' or '~')))
        {
            return false;
        }
        string actual = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(challenge));
    }

    private IResult RedirectError(string redirectUri, string? state, string error) =>
        Redirect(redirectUri, state, "error", error);

    private IResult Redirect(string redirectUri, string? state, string name, string value)
    {
        Dictionary<string, string?> parameters = new() { [name] = value, ["iss"] = issuer };
        if (state is not null)
        {
            parameters["state"] = state;
        }
        return Results.Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(redirectUri, parameters));
    }

    private static IResult WaitingPage(HttpContext context, string id, string verificationCode)
    {
        context.Response.Headers["Refresh"] = $"1;url={StatusPath}?id={id}";
        return Page(context, "Approve the connection in YACMan",
            $"Open YACMan and approve the connection request with verification code {verificationCode}. Keep this page open.");
    }

    private static IResult Page(HttpContext context, string title, string message, int statusCode = StatusCodes.Status200OK)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
        context.Response.Headers.XFrameOptions = "DENY";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        // Titles and messages are fixed text and generated digits, never request input.
        return Results.Content($"""
            <!doctype html>
            <html lang="en">
            <head><meta charset="utf-8"><title>YACMan - {title}</title></head>
            <body style="font-family: system-ui, sans-serif; margin: 3em; max-width: 40em">
            <h1>{title}</h1>
            <p>{message}</p>
            </body>
            </html>
            """, "text/html; charset=utf-8", statusCode: statusCode);
    }

    private sealed record PendingAuthorization(McpAuthorizationRequest Request, string? State, string Challenge,
        DateTimeOffset Expires, Task<bool> Decision);

    private sealed record AuthorizationCode(string RedirectUri, string Challenge, DateTimeOffset Expires);
}
