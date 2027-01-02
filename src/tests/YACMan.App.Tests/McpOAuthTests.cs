using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

internal static class McpOAuthTestClient
{
    public const string RedirectUri = "http://127.0.0.1:50123/callback";
    public const string Verifier = "test-verifier-0123456789-abcdefghijklmnopqrstuvwxyz";
    public static string Challenge => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    public static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false });

    public static string AuthorizeUrl(McpServerService server, string clientId = "yacman", string redirectUri = RedirectUri) =>
        $"http://127.0.0.1:{server.Port}/authorize?response_type=code&client_id={clientId}" +
        $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_challenge={Challenge}&code_challenge_method=S256" +
        $"&state=abc&resource={Uri.EscapeDataString(server.Endpoint)}";

    public static async Task<Uri> AuthorizeAsync(HttpClient client, McpServerService server, CancellationToken token)
    {
        using HttpResponseMessage first = await client.GetAsync(AuthorizeUrl(server), token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        string refresh = first.Headers.GetValues("Refresh").Single();
        Uri status = new(new Uri(server.Endpoint), refresh[(refresh.IndexOf("url=", StringComparison.Ordinal) + 4)..]);
        for (int attempt = 0; attempt < 100; attempt++)
        {
            using HttpResponseMessage response = await client.GetAsync(status, token);
            if (response.StatusCode == HttpStatusCode.Found)
            {
                return response.Headers.Location!;
            }
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await Task.Delay(20, token);
        }
        throw new TimeoutException("The authorization was not completed.");
    }

    public static Task<HttpResponseMessage> ExchangeAsync(HttpClient client, McpServerService server, string code,
        string verifier, CancellationToken token) =>
        client.PostAsync($"http://127.0.0.1:{server.Port}/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "yacman",
            ["redirect_uri"] = RedirectUri,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["resource"] = server.Endpoint
        }), token);

    public static string Parameter(Uri uri, string name) => uri.Query.TrimStart('?').Split('&')
        .Select(part => part.Split('=', 2))
        .Where(part => part[0] == name)
        .Select(part => Uri.UnescapeDataString(part[1]))
        .Single();

    public static async Task<string> GetTokenAsync(McpServerService server, CancellationToken token)
    {
        using HttpClient client = CreateClient();
        Uri redirect = await AuthorizeAsync(client, server, token);
        using HttpResponseMessage response = await ExchangeAsync(client, server, Parameter(redirect, "code"), Verifier, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return body.RootElement.GetProperty("access_token").GetString()!;
    }
}

public sealed class McpOAuthTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private static async Task<McpServerService> StartAsync(bool approve, TimeProvider? time = null)
    {
        McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
        McpPowerShellRunner powerShell = new(null!, approval);
        McpFileRunner files = new(null!, powerShell, null!, approval);
        McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
            new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(null!, null!, null!, approval), (_, _) => Task.FromResult(approve), isAvailable: true, time: time);
        await server.StartAsync(McpServerService.SelectFreePort());
        return server;
    }

    private static async Task<HttpStatusCode> CallMcpAsync(HttpClient client, McpServerService server, string accessToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, server.Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestToken);
        return response.StatusCode;
    }

    [Fact]
    public async Task UnauthenticatedRequestLeadsToDiscoveryMetadata()
    {
        await using McpServerService server = await StartAsync(approve: true);
        using HttpClient client = McpOAuthTestClient.CreateClient();
        string origin = $"http://127.0.0.1:{server.Port}";

        using HttpResponseMessage response = await client.GetAsync(server.Endpoint, TestToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains($"resource_metadata=\"{origin}/.well-known/oauth-protected-resource/mcp\"",
            response.Headers.WwwAuthenticate.ToString());

        string resource = await client.GetStringAsync($"{origin}/.well-known/oauth-protected-resource/mcp", TestToken);
        Assert.Contains(server.Endpoint, resource);
        string metadata = await client.GetStringAsync($"{origin}/.well-known/oauth-authorization-server", TestToken);
        Assert.Contains($"\"authorization_endpoint\":\"{origin}/authorize\"", metadata);
        Assert.Contains("\"code_challenge_methods_supported\":[\"S256\"]", metadata);
    }

    [Fact]
    public async Task ApprovedClientReceivesSingleUseCodeAndToken()
    {
        await using McpServerService server = await StartAsync(approve: true);
        using HttpClient client = McpOAuthTestClient.CreateClient();

        Uri redirect = await McpOAuthTestClient.AuthorizeAsync(client, server, TestToken);
        Assert.StartsWith(McpOAuthTestClient.RedirectUri, redirect.AbsoluteUri);
        Assert.Equal("abc", McpOAuthTestClient.Parameter(redirect, "state"));
        string code = McpOAuthTestClient.Parameter(redirect, "code");

        using HttpResponseMessage response = await McpOAuthTestClient.ExchangeAsync(client, server, code,
            McpOAuthTestClient.Verifier, TestToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestToken));
        string accessToken = body.RootElement.GetProperty("access_token").GetString()!;
        Assert.NotEqual(HttpStatusCode.Unauthorized, await CallMcpAsync(client, server, accessToken));

        using HttpResponseMessage reused = await McpOAuthTestClient.ExchangeAsync(client, server, code,
            McpOAuthTestClient.Verifier, TestToken);
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
    }

    [Fact]
    public async Task WrongVerifierIsRejected()
    {
        await using McpServerService server = await StartAsync(approve: true);
        using HttpClient client = McpOAuthTestClient.CreateClient();
        Uri redirect = await McpOAuthTestClient.AuthorizeAsync(client, server, TestToken);

        using HttpResponseMessage response = await McpOAuthTestClient.ExchangeAsync(client, server,
            McpOAuthTestClient.Parameter(redirect, "code"), new string('x', 50), TestToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_grant", await response.Content.ReadAsStringAsync(TestToken));
    }

    [Fact]
    public async Task DeniedClientReceivesNoCode()
    {
        await using McpServerService server = await StartAsync(approve: false);
        using HttpClient client = McpOAuthTestClient.CreateClient();

        Uri redirect = await McpOAuthTestClient.AuthorizeAsync(client, server, TestToken);

        Assert.Equal("access_denied", McpOAuthTestClient.Parameter(redirect, "error"));
        Assert.DoesNotContain("code=", redirect.Query);
    }

    [Fact]
    public async Task ExpiredApprovalCannotIssueCodeWhenBrowserPollsLate()
    {
        AdjustableTime time = new();
        await using McpServerService server = await StartAsync(approve: true, time);
        using HttpClient client = McpOAuthTestClient.CreateClient();

        using HttpResponseMessage first = await client.GetAsync(McpOAuthTestClient.AuthorizeUrl(server), TestToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        string refresh = first.Headers.GetValues("Refresh").Single();
        Uri status = new(new Uri(server.Endpoint), refresh[(refresh.IndexOf("url=", StringComparison.Ordinal) + 4)..]);
        time.Offset = TimeSpan.FromMinutes(6);

        using HttpResponseMessage expired = await client.GetAsync(status, TestToken);

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Null(expired.Headers.Location);
        Assert.Contains("expired", await expired.Content.ReadAsStringAsync(TestToken), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("other", McpOAuthTestClient.RedirectUri)]
    [InlineData("yacman", "http://localhost:50123/callback")]
    [InlineData("yacman", "https://127.0.0.1:50123/callback")]
    [InlineData("yacman", "http://127.0.0.1:80/callback")]
    [InlineData("yacman", "http://127.0.0.1:50123@example.com/callback")]
    [InlineData("yacman", "http://example.com:50123/callback")]
    public async Task UnknownClientOrRedirectIsNotRedirected(string clientId, string redirectUri)
    {
        await using McpServerService server = await StartAsync(approve: true);
        using HttpClient client = McpOAuthTestClient.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            McpOAuthTestClient.AuthorizeUrl(server, clientId, redirectUri), TestToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("Host", "attacker.example", HttpStatusCode.BadRequest)]
    [InlineData("Host", "localhost", HttpStatusCode.BadRequest)]
    [InlineData("Origin", "http://attacker.example", HttpStatusCode.Forbidden)]
    [InlineData("Origin", "null", HttpStatusCode.Forbidden)]
    [InlineData("Sec-Fetch-Site", "cross-site", HttpStatusCode.Forbidden)]
    [InlineData("Sec-Fetch-Site", "same-site", HttpStatusCode.Forbidden)]
    [InlineData("Sec-Fetch-Site", "none", HttpStatusCode.OK)]
    [InlineData("Sec-Fetch-Site", "same-origin", HttpStatusCode.OK)]
    public async Task BrowserAndRebindingRequestsAreRejected(string header, string value, HttpStatusCode expected)
    {
        await using McpServerService server = await StartAsync(approve: true);
        using HttpClient client = McpOAuthTestClient.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, McpOAuthTestClient.AuthorizeUrl(server));
        request.Headers.Add(header, header == "Host" ? $"{value}:{server.Port}" : value);

        using HttpResponseMessage response = await client.SendAsync(request, TestToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task AccessTokenExpires()
    {
        AdjustableTime time = new();
        await using McpServerService server = await StartAsync(approve: true, time);
        using HttpClient client = McpOAuthTestClient.CreateClient();
        string accessToken = await McpOAuthTestClient.GetTokenAsync(server, TestToken);
        Assert.NotEqual(HttpStatusCode.Unauthorized, await CallMcpAsync(client, server, accessToken));

        time.Offset = McpAuthorizationServer.TokenLifetime;

        Assert.Equal(HttpStatusCode.Unauthorized, await CallMcpAsync(client, server, accessToken));
    }

    private sealed class AdjustableTime : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }
}
