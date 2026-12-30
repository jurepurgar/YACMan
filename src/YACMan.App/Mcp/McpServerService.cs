using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using YACMan.App.Mcp.Tools;

namespace YACMan.App.Mcp;

internal sealed class McpServerService(McpConnectionTreeTool treeTool, McpEventLogTools eventLogTools, McpFileTools fileTools) : IAsyncDisposable
{
    private WebApplication? application;

    public bool IsRunning => application is not null;
    public int Port { get; private set; }
    public string? Token { get; private set; }
    public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    public static int SelectFreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task StartAsync(int port)
    {
        if (application is not null)
        {
            throw new InvalidOperationException("The MCP server is already running.");
        }
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.Services.AddMcpServer().WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients)
            .WithTools(treeTool).WithTools(eventLogTools).WithTools(fileTools);
        WebApplication next = builder.Build();
        next.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Host.Host != IPAddress.Loopback.ToString() || context.Request.Host.Port != port)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (context.Request.Headers.ContainsKey("Origin"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!HasValidBearerToken(context.Request.Headers.Authorization, token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
            await nextMiddleware();
        });
        next.MapMcp("/mcp");
        try
        {
            await next.StartAsync();
        }
        catch
        {
            await next.DisposeAsync();
            throw;
        }

        application = next;
        Port = port;
        Token = token;
    }

    public async Task StopAsync()
    {
        WebApplication? current = application;
        application = null;
        Token = null;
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

    private static bool HasValidBearerToken(string? authorization, string expectedToken)
    {
        const string prefix = "Bearer ";
        if (authorization is null || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] presented = Encoding.UTF8.GetBytes(authorization[prefix.Length..].Trim());
        byte[] expected = Encoding.UTF8.GetBytes(expectedToken);
        return presented.Length == expected.Length && CryptographicOperations.FixedTimeEquals(presented, expected);
    }
}
