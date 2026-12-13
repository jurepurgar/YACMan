using System.ComponentModel;
using System.Runtime.InteropServices;
using AxMSTSCLib;
using MSTSCLib;

namespace YACMan.Rdp;

public sealed class RdpSessionView : UserControl
{
    private readonly AxHost host;
    private readonly System.Windows.Forms.Timer resizeTimer = new() { Interval = 300 };
    private bool connected;
    private bool resizeFailed;

    public int ClientVersion { get; }
    public string? ClientWarning { get; }
    public event EventHandler? Connected;
    public event EventHandler<int>? Disconnected;
    public event EventHandler<string?>? DisplayResizeStatusChanged;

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
            (type.GetEvent("OnDisconnected") ?? throw new InvalidOperationException("The RDP wrapper has no disconnected event."))
                .AddEventHandler(host, new AxMSTSCLib.IMsTscAxEvents_OnDisconnectedEventHandler(Client_OnDisconnected));
            Controls.Add(host);
            ((ISupportInitialize)host).EndInit();
            host.ClientSizeChanged += Host_ClientSizeChanged;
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

    public void Connect(string server)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            throw new ArgumentException("Enter a server name or address.", nameof(server));
        }

        IMsRdpClient9 client = Client;
        Size size = GetDesktopSize();
        client.DesktopWidth = size.Width;
        client.DesktopHeight = size.Height;
        client.Server = server.Trim();
        client.AdvancedSettings7.EnableCredSspSupport = true;
        client.AdvancedSettings2.SmartSizing = true;
        client.Connect();
    }

    public void Disconnect()
    {
        IMsRdpClient9 client = Client;
        if (client.Connected != 0)
        {
            client.Disconnect();
        }
    }

    private void Client_OnConnected(object? sender, EventArgs e)
    {
        connected = true;
        resizeFailed = false;
        Connected?.Invoke(this, EventArgs.Empty);
        ScheduleDisplayResize();
    }

    private void Client_OnDisconnected(object _, IMsTscAxEvents_OnDisconnectedEvent e)
    {
        connected = false;
        resizeTimer.Stop();
        Disconnected?.Invoke(this, e.discReason);
    }

    private void Host_ClientSizeChanged(object? sender, EventArgs e)
    {
        ScheduleDisplayResize();
    }

    private void ScheduleDisplayResize()
    {
        resizeTimer.Stop();
        if (connected && host.ClientSize.Width > 0 && host.ClientSize.Height > 0 &&
            FindForm()?.WindowState != FormWindowState.Minimized)
        {
            resizeTimer.Start();
        }
    }

    private void ResizeTimer_Tick(object? sender, EventArgs e)
    {
        resizeTimer.Stop();
        if (!connected || host.ClientSize.Width <= 0 || host.ClientSize.Height <= 0 ||
            FindForm()?.WindowState == FormWindowState.Minimized)
        {
            return;
        }

        Size size = GetDesktopSize();
        try
        {
            // Physical dimensions are unspecified; keep the remote scale at 100%.
            Client.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, 0, 0, 0, 100, 100);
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
