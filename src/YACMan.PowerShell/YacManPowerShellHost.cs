using System.Collections.ObjectModel;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;

namespace YACMan.PowerShell;

internal sealed class YacManPowerShellHost : PSHost
{
    private readonly YacManPowerShellHostUi ui;

    public YacManPowerShellHost()
    {
        ui = new(this);
    }

    public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;
    public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;
    public override Guid InstanceId { get; } = Guid.NewGuid();
    public override string Name => "YACMan";
    public override PSObject PrivateData => null!;
    public override PSHostUserInterface UI => ui;
    public override Version Version => new(1, 0);

    public void SetOutput(Action<string>? write) => ui.SetOutput(write);
    public void Resize(int columns, int rows) => ui.Raw.SetSize(columns, rows);

    public override void EnterNestedPrompt() => throw new HostException("Nested prompts are not supported.");
    public override void ExitNestedPrompt() { }
    public override void NotifyBeginApplication() { }
    public override void NotifyEndApplication() { }
    public override void SetShouldExit(int exitCode) { }
}

internal sealed class YacManPowerShellHostUi : PSHostUserInterface
{
    private readonly YacManPowerShellHost host;
    private Action<string>? write;

    public YacManPowerShellHostUi(YacManPowerShellHost host)
    {
        this.host = host;
        Raw = new(Emit);
    }

    internal YacManPowerShellHostRawUi Raw { get; }
    public override PSHostRawUserInterface RawUI => Raw;
    public override bool SupportsVirtualTerminal => true;

    public void SetOutput(Action<string>? output) => write = output;

    public override void Write(string value) => Emit(value);
    public override void Write(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value) =>
        Emit(FormatColor(foregroundColor, backgroundColor, value));
    public override void WriteLine() => Emit(Environment.NewLine);
    public override void WriteLine(string value) => Emit(value + Environment.NewLine);
    public override void WriteLine(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value) =>
        Emit(FormatColor(foregroundColor, backgroundColor, value) + Environment.NewLine);
    public override void WriteErrorLine(string value) => Emit($"\u001b[31m{value}\u001b[0m{Environment.NewLine}");
    public override void WriteDebugLine(string message) => Emit($"DEBUG: {message}{Environment.NewLine}");
    public override void WriteVerboseLine(string message) => Emit($"VERBOSE: {message}{Environment.NewLine}");
    public override void WriteWarningLine(string message) => Emit($"WARNING: {message}{Environment.NewLine}");
    public override void WriteInformation(InformationRecord record) =>
        Emit(record.MessageData?.ToString() + Environment.NewLine);
    public override void WriteProgress(long sourceId, ProgressRecord record)
    {
        if (record.RecordType == ProgressRecordType.Completed)
        {
            Emit("\r\u001b[2K");
            return;
        }
        string percent = record.PercentComplete >= 0 ? $" {record.PercentComplete}%" : string.Empty;
        Emit($"\r\u001b[2K{record.Activity}: {record.StatusDescription}{percent}");
    }

    public override string ReadLine() => throw new HostException("Interactive line input is managed by YACMan.");
    public override SecureString ReadLineAsSecureString() => throw new HostException("Interactive secure input is managed by YACMan.");

    public override Dictionary<string, PSObject> Prompt(string caption, string message, Collection<FieldDescription> descriptions) =>
        throw new HostException("Structured prompts are not supported by the terminal host yet.");

    public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName) =>
        throw new HostException("Credential prompts are handled by YACMan before connecting.");

    public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName,
        PSCredentialTypes allowedCredentialTypes, PSCredentialUIOptions options) =>
        throw new HostException("Credential prompts are handled by YACMan before connecting.");

    public override int PromptForChoice(string caption, string message, Collection<ChoiceDescription> choices, int defaultChoice) =>
        throw new HostException("Interactive choices are not supported by the terminal host yet.");

    private void Emit(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            write?.Invoke(value);
        }
    }

    private static string FormatColor(ConsoleColor foreground, ConsoleColor background, string value) =>
        $"\u001b[38;5;{ConsoleColorIndex(foreground)};48;5;{ConsoleColorIndex(background)}m{value}\u001b[0m";

    private static int ConsoleColorIndex(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => 0,
        ConsoleColor.DarkRed => 1,
        ConsoleColor.DarkGreen => 2,
        ConsoleColor.DarkYellow => 3,
        ConsoleColor.DarkBlue => 4,
        ConsoleColor.DarkMagenta => 5,
        ConsoleColor.DarkCyan => 6,
        ConsoleColor.Gray => 7,
        ConsoleColor.DarkGray => 8,
        ConsoleColor.Red => 9,
        ConsoleColor.Green => 10,
        ConsoleColor.Yellow => 11,
        ConsoleColor.Blue => 12,
        ConsoleColor.Magenta => 13,
        ConsoleColor.Cyan => 14,
        ConsoleColor.White => 15,
        _ => 7
    };
}

internal sealed class YacManPowerShellHostRawUi(Action<string> write) : PSHostRawUserInterface
{
    private Size size = new(120, 30);
    private ConsoleColor foreground = ConsoleColor.Gray;
    private ConsoleColor background = ConsoleColor.Black;
    private Coordinates cursor = new(0, 0);

    public override ConsoleColor ForegroundColor { get => foreground; set => foreground = value; }
    public override ConsoleColor BackgroundColor { get => background; set => background = value; }
    public override Coordinates CursorPosition { get => cursor; set => cursor = value; }
    public override Coordinates WindowPosition { get; set; }
    public override int CursorSize { get; set; } = 25;
    public override Size BufferSize { get => size; set => size = value; }
    public override Size WindowSize { get => size; set => size = value; }
    public override Size MaxWindowSize => new(500, 200);
    public override Size MaxPhysicalWindowSize => new(500, 200);
    public override bool KeyAvailable => false;
    public override string WindowTitle { get; set; } = "YACMan PowerShell";

    public void SetSize(int columns, int rows) => size = new(Math.Max(1, columns), Math.Max(1, rows));
    public override KeyInfo ReadKey(ReadKeyOptions options) => throw new HostException("Key input is managed by YACMan.");
    public override void FlushInputBuffer() { }
    public override BufferCell[,] GetBufferContents(Rectangle rectangle) => new BufferCell[0, 0];
    public override void ScrollBufferContents(Rectangle source, Coordinates destination, Rectangle clip, BufferCell fill) { }

    public override void SetBufferContents(Rectangle rectangle, BufferCell fill)
    {
        if (rectangle.Top == -1 && rectangle.Bottom == -1 && rectangle.Left == -1 && rectangle.Right == -1)
        {
            write("\u001b[2J\u001b[H");
        }
    }

    public override void SetBufferContents(Coordinates origin, BufferCell[,] contents)
    {
    }
}
