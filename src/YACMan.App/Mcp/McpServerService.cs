using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using System.Net;
using System.Net.Sockets;
using YACMan.App.Mcp.Tools;

namespace YACMan.App.Mcp;

internal sealed class McpServerService(McpConnectionTreeTool treeTool, McpEventLogTools eventLogTools, McpFileTools fileTools,
    McpCommandTools commandTools, Func<McpAuthorizationRequest, CancellationToken, Task<bool>> approveClient, bool isAvailable, TimeProvider? time = null) : IAsyncDisposable
{
    private WebApplication? application;
    private McpAuthorizationServer? authorization;

    public bool IsAvailable => isAvailable;
    public bool IsRunning => application is not null;
    public int Port { get; private set; }
    public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    public static int SelectFreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task StartAsync(int port)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException("MCP is experimental. Restart YACMan with --enable-mcp to make it available.");
        }
        if (application is not null)
        {
            throw new InvalidOperationException("The MCP server is already running.");
        }
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        string origin = $"http://127.0.0.1:{port}";
        McpAuthorizationServer nextAuthorization = new(origin, approveClient, time ?? TimeProvider.System);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.Services.AddMcpServer().WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients)
            .WithTools(treeTool).WithTools(eventLogTools).WithTools(fileTools).WithTools(commandTools);
        WebApplication next = builder.Build();
        next.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Host.Host != IPAddress.Loopback.ToString() || context.Request.Host.Port != port)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // Navigations and image loads send no Origin, but browsers mark where they came from.
            string fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
            if (context.Request.Headers.ContainsKey("Origin") || fetchSite is not ("" or "none" or "same-origin"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (context.Request.Path.StartsWithSegments("/mcp") &&
                !HasValidBearerToken(context.Request.Headers.Authorization, nextAuthorization))
            {
                string error = context.Request.Headers.Authorization.Count > 0 ? "error=\"invalid_token\", " : "";
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate =
                    $"Bearer {error}resource_metadata=\"{origin}{McpAuthorizationServer.ResourceMetadataPath}/mcp\"";
                return;
            }
            await nextMiddleware();
        });
        nextAuthorization.Map(next);
        next.MapMcp("/mcp");
        try
        {
            await next.StartAsync();
        }
        catch
        {
            await next.DisposeAsync();
            nextAuthorization.Dispose();
            throw;
        }

        application = next;
        authorization = nextAuthorization;
        Port = port;
    }

    public async Task StopAsync()
    {
        WebApplication? current = application;
        application = null;
        authorization?.Dispose();
        authorization = null;
        Port = 0;
        if (current is null)
        {
            return;
        }
        try
        {
            await current.StopAsync();
        }
        finally
        {
            await current.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private static bool HasValidBearerToken(string? header, McpAuthorizationServer authorization)
    {
        const string prefix = "Bearer ";
        return header is not null && header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            authorization.IsValidToken(header[prefix.Length..].Trim());
    }
}
