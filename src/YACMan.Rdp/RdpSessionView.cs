using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using AxMSTSCLib;
using MSTSCLib;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Rdp;

public sealed class RdpSessionView : UserControl
{
    private readonly AxHost host;
    private readonly System.Windows.Forms.Timer resizeTimer = new() { Interval = 300 };
    private bool connected;
    private bool displayReady;
    private bool resizeFailed;
    private Size? lastRequestedSize;

    public int ClientVersion { get; }
    public string? ClientWarning { get; }
    public event EventHandler? Connected;
    public event EventHandler<RdpDisconnectInfo>? Disconnected;
    public event EventHandler<string?>? DisplayResizeStatusChanged;
    public event EventHandler<string>? SettingUnavailable;

    public RdpSessionView()
    {
        (host, ClientVersion, ClientWarning) = RdpClientFactory.Create();
        try
        {
            ((ISupportInitialize)host).BeginInit();
            host.Dock = DockStyle.Fill;
            Type type = host.GetType();
            (type.GetEvent("OnConnected") ?? throw new InvalidOperationException("The RDP wrapper has no connected event."))
                .AddEventHandler(host, new EventHandler(Client_OnConnected));
            (type.GetEvent("OnLoginComplete") ?? throw new InvalidOperationException("The RDP wrapper has no login-complete event."))
                .AddEventHandler(host, new EventHandler(Client_OnLoginComplete));
            (type.GetEvent("OnDisconnected") ?? throw new InvalidOperationException("The RDP wrapper has no disconnected event."))
                .AddEventHandler(host, new AxMSTSCLib.IMsTscAxEvents_OnDisconnectedEventHandler(Client_OnDisconnected));
            Controls.Add(host);
            ((ISupportInitialize)host).EndInit();
            host.ClientSizeChanged += Host_ClientSizeChanged;
            host.VisibleChanged += Host_ClientSizeChanged;
            resizeTimer.Tick += ResizeTimer_Tick;
        }
        catch
        {
            resizeTimer.Dispose();
            host.Dispose();
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            resizeTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private IMsRdpClient9 Client => host.GetOcx() as IMsRdpClient9
        ?? throw new InvalidOperationException("The RDP control does not support the required client 9 interface.");

    public void Connect(RdpConnectionPlan plan, ResolvedCredentials credentials, SecretValue? gatewayToken = null,
        ResolvedCredentials? gatewayCredentials = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(credentials);
        IMsRdpClient9 client = Client;
        Size size = GetDesktopSize();
        client.DesktopWidth = size.Width;
        client.DesktopHeight = size.Height;
        lastRequestedSize = size;
        client.Server = plan.Host;
        client.AdvancedSettings2.RDPPort = plan.Connection.Port;
        client.AdvancedSettings7.ConnectToAdministerServer = plan.Connection.ConnectToAdministerServer;
        if (plan.Connection.LoadBalanceInfo is not null)
        {
            client.AdvancedSettings2.LoadBalanceInfo = plan.Connection.LoadBalanceInfo;
        }

        if (plan.Connection.StartProgram is not null)
        {
            client.SecuredSettings2.StartProgram = plan.Connection.StartProgram;
        }

        if (plan.Connection.WorkingDirectory is not null)
        {
            client.SecuredSettings2.WorkDir = plan.Connection.WorkingDirectory;
        }

        bool hasExplicitGateway = !string.IsNullOrWhiteSpace(plan.Gateway.Hostname);
        client.TransportSettings.GatewayProfileUsageMethod = hasExplicitGateway ? 1u : 0u;
        client.TransportSettings.GatewayUsageMethod = plan.Gateway.Usage switch
        {
            RdpGatewayUsage.Never => 0,
            RdpGatewayUsage.Always => 1,
            RdpGatewayUsage.Detect => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(plan))
        };
        if (hasExplicitGateway)
        {
            client.TransportSettings.GatewayHostname = plan.Gateway.Hostname;
        }
        if (plan.Gateway.Usage != RdpGatewayUsage.Never)
        {
            bool separateCredentials = plan.Gateway.Credentials is RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken
                or RdpGatewayCredentials.DirectPassword or RdpGatewayCredentials.DirectToken;
            if (separateCredentials && gatewayToken is not null)
            {
                string cookie = RdpGatewayCookie.Protect(gatewayToken.Bytes.Span);
                client.TransportSettings3.GatewayEncryptedAuthCookie = cookie;
                client.TransportSettings3.GatewayEncryptedAuthCookieSize = (uint)cookie.Length;
                client.TransportSettings3.GatewayCredsSource = 5;
            }
            else
            {
                client.TransportSettings.GatewayCredsSource = plan.Gateway.Credentials switch
                {
                    RdpGatewayCredentials.Connection or RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken or
                        RdpGatewayCredentials.DirectPassword or RdpGatewayCredentials.DirectToken => 0,
                    RdpGatewayCredentials.SmartCard => 1,
                    _ => throw new ArgumentOutOfRangeException(nameof(plan))
                };
                ResolvedCredentials? gatewayPassword = plan.Gateway.Credentials switch
                {
                    RdpGatewayCredentials.Connection when credentials.Password is not null => credentials,
                    RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken or RdpGatewayCredentials.DirectPassword or RdpGatewayCredentials.DirectToken => gatewayCredentials ?? throw new InvalidOperationException("The gateway credentials are required."),
                    _ => null
                };
                if (gatewayPassword is not null)
                {
                    if (gatewayPassword.Username is null || gatewayPassword.Password is null)
                    {
                        throw new InvalidOperationException("The gateway username and password are required.");
                    }
                    client.TransportSettings2.GatewayCredSharing = 0;
                    client.TransportSettings2.GatewayUsername = gatewayPassword.Username;
                    if (gatewayPassword.Domain is not null)
                    {
                        client.TransportSettings2.GatewayDomain = gatewayPassword.Domain;
                    }
                    client.TransportSettings2.GatewayPassword = new UTF8Encoding(false, true).GetString(gatewayPassword.Password.Bytes.Span);
                }
                else if (plan.Gateway.Credentials == RdpGatewayCredentials.Connection)
                {
                    client.TransportSettings2.GatewayCredSharing = 1;
                }
            }
        }
        client.AdvancedSettings7.EnableCredSspSupport = plan.Security.EnableCredSsp;
        RdpLocalResources.Apply(client, plan.Resources);
        if (plan.Resources.WebAuthn)
        {
            if (RdpLocalResources.IsWebAuthnPluginAvailable())
            {
                RdpLocalResources.EnableWebAuthn(client);
            }
            else
            {
                SettingUnavailable?.Invoke(this, "WebAuthn redirection was requested, but the Windows WebAuthn plug-in is unavailable. The connection will continue without configuring it.");
            }
        }
        client.AdvancedSettings5.AuthenticationLevel = plan.Security.ServerAuthentication switch
        {
            RdpServerAuthentication.AlwaysConnect => 0,
            RdpServerAuthentication.Warn => 2,
            RdpServerAuthentication.DoNotConnect => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(plan))
        };

        client.AdvancedSettings2.SmartSizing = true;
        if (credentials.Username is not null)
        {
            client.UserName = credentials.Username;
            if (credentials.Domain is not null)
            {
                client.Domain = credentials.Domain;
            }

            if (credentials.Password is { } password)
            {
                client.AdvancedSettings2.ClearTextPassword = new UTF8Encoding(false, true).GetString(password.Bytes.Span);
            }
        }
        client.Connect();
    }

    public bool Disconnect()
    {
        IMsRdpClient9 client = Client;
        if (client.Connected != 1)
        {
            // Disposing the control also cancels a connection that is still being established.
            return false;
        }

        client.Disconnect();
        return true;
    }

    private void Client_OnConnected(object? sender, EventArgs e)
    {
        connected = true;
        displayReady = false;
        resizeFailed = false;
        Connected?.Invoke(this, EventArgs.Empty);
    }

    private void Client_OnLoginComplete(object? sender, EventArgs e)
    {
        if (!connected)
        {
            return;
        }

        displayReady = true;
        ScheduleDisplayResize();
    }

    private void Client_OnDisconnected(object _, IMsTscAxEvents_OnDisconnectedEvent e)
    {
        connected = false;
        displayReady = false;
        resizeTimer.Stop();
        int? extendedReason = null;
        string? description = null;
        string? descriptionError = null;
        if (e.discReason is not (0 or 1 or 2))
        {
            try
            {
                IMsRdpClient9 client = Client;
                extendedReason = (int)client.ExtendedDisconnectReason;
                description = client.GetErrorDescription(unchecked((uint)e.discReason), unchecked((uint)extendedReason.Value));
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                descriptionError = ex.Message;
            }
        }
        Disconnected?.Invoke(this, new RdpDisconnectInfo(e.discReason, extendedReason, description, descriptionError));
    }

    private void Host_ClientSizeChanged(object? sender, EventArgs e)
    {
        ScheduleDisplayResize();
    }

    private void ScheduleDisplayResize()
    {
        resizeTimer.Stop();
        if (connected && displayReady && host.Visible && host.ClientSize.Width > 0 && host.ClientSize.Height > 0 &&
            FindForm()?.WindowState != FormWindowState.Minimized && GetDesktopSize() != lastRequestedSize)
        {
            resizeTimer.Start();
        }
    }

    private void ResizeTimer_Tick(object? sender, EventArgs e)
    {
        resizeTimer.Stop();
        if (!connected || !displayReady || !host.Visible || host.ClientSize.Width <= 0 || host.ClientSize.Height <= 0 ||
            FindForm()?.WindowState == FormWindowState.Minimized)
        {
            return;
        }

        Size size = GetDesktopSize();
        if (size == lastRequestedSize)
        {
            return;
        }

        try
        {
            // Physical dimensions are unspecified; keep the remote scale at 100%.
            Client.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, 0, 0, 0, 100, 100);
            lastRequestedSize = size;
            if (resizeFailed)
            {
                resizeFailed = false;
                DisplayResizeStatusChanged?.Invoke(this, null);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            resizeFailed = true;
            DisplayResizeStatusChanged?.Invoke(this, ex.Message);
        }
    }

    private Size GetDesktopSize()
    {
        // RDP display updates require an even width and dimensions between 200 and 8192.
        int width = Math.Clamp(host.ClientSize.Width, 200, 8192) & ~1;
        int height = Math.Clamp(host.ClientSize.Height, 200, 8192);
        return new Size(width, height);
    }
}
