using TerminalView;

namespace TerminalView.Demo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var window = new Form { Text = "Terminal demo - Command Prompt", ClientSize = new Size(900, 600) };
        using var terminal = new TerminalControl { Dock = DockStyle.Fill };
        window.Controls.Add(terminal);
        CommandPromptSession? session = null;
        bool closing = false;
        bool allowClose = false;
        bool stopped = false;

        void Post(Action action)
        {
            if (!window.IsDisposed && window.IsHandleCreated)
            {
                try
                {
                    window.BeginInvoke(() =>
                    {
                        if (!closing && !window.IsDisposed)
                        {
                            action();
                        }
                    });
                }
                catch (InvalidOperationException) when (window.IsDisposed || !window.IsHandleCreated)
                {
                }
            }
        }

        async void StopSession(Exception? error)
        {
            if (stopped || closing)
            {
                return;
            }
            stopped = true;
            if (error is not null)
            {
                MessageBox.Show(window, error.Message, "Command Prompt error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            if (session is not null)
            {
                await session.DisposeAsync();
            }
            if (!closing && !terminal.IsDisposed)
            {
                terminal.Write("\r\n[Command Prompt exited.]\r\n");
            }
        }

        terminal.DataToSend += (_, data) =>
        {
            if (!stopped)
            {
                try
                {
                    session?.Send(data);
                }
                catch (InvalidOperationException ex)
                {
                    StopSession(ex);
                }
            }
        };
        terminal.TerminalSizeChanged += (_, _) =>
        {
            if (session is not null && !stopped)
            {
                try
                {
                    session.Resize(terminal.Columns, terminal.Rows);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentOutOfRangeException)
                {
                    StopSession(ex);
                }
            }
        };
        window.Shown += (_, _) =>
        {
            try
            {
                session = CommandPromptSession.Start(terminal.Columns, terminal.Rows,
                    data => Post(() => terminal.Write(data)), error => Post(() => StopSession(error)));
                terminal.Focus();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or IOException or ArgumentOutOfRangeException)
            {
                StopSession(ex);
            }
        };
        window.FormClosing += async (_, e) =>
        {
            if (closing)
            {
                e.Cancel = !allowClose;
                return;
            }
            closing = true;
            e.Cancel = true;
            if (session is not null)
            {
                await session.DisposeAsync();
            }
            allowClose = true;
            window.Close();
        };
        Application.Run(window);
    }
}
