using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.PowerShell;

namespace YACMan.App.Mcp.Tools;

internal sealed class McpEventLogTools(McpPowerShellRunner runner)
{
    private const int MaxLogs = 500;
    private const int MaxEvents = 1000;

    private static readonly PowerShellScriptDefinition ListLogs = new("List event logs", """
        param([string] $NamePattern, [bool] $IncludeEmpty, [int] $Limit)
        $ErrorActionPreference = 'Stop'
        $problems = @()
        $logs = @(Get-WinEvent -ListLog $NamePattern -ErrorAction SilentlyContinue -ErrorVariable problems |
            Where-Object { $IncludeEmpty -or $_.RecordCount -gt 0 })
        $problems = @($problems | Where-Object { $_.FullyQualifiedErrorId -notlike 'NoMatchingLogsFound*' })
        if ($problems.Count -gt 0)
        {
            Write-Warning "$($problems.Count) log(s) could not be read. First error: $($problems[0])"
        }
        $logs | Sort-Object LogName | Select-Object -First $Limit | ForEach-Object {
            [pscustomobject]@{
                LogName = $_.LogName
                RecordCount = $_.RecordCount
                IsEnabled = $_.IsEnabled
                LogType = "$($_.LogType)"
            }
        }
        """, showsOutput: true);

    private static readonly PowerShellScriptDefinition ReadLog = new("Read event log", """
        param([string] $LogName, [string] $XPath, [string] $FilterXml, [int] $Limit)
        $ErrorActionPreference = 'Stop'
        $query = @{ MaxEvents = $Limit }
        if ($FilterXml)
        {
            $query.FilterXml = $FilterXml
        }
        else
        {
            $query.LogName = $LogName
            if ($XPath)
            {
                $query.FilterXPath = $XPath
            }
        }
        try
        {
            $events = @(Get-WinEvent @query)
        }
        catch
        {
            if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*')
            {
                return
            }
            throw
        }
        foreach ($record in $events)
        {
            $message = $record.Message
            if (-not $message)
            {
                $message = @($record.Properties | ForEach-Object { $_.Value }) -join '; '
            }
            $truncated = $message.Length -gt 4000
            if ($truncated)
            {
                $message = $message.Substring(0, 4000)
            }
            $timeCreated = $null
            if ($record.TimeCreated)
            {
                $timeCreated = $record.TimeCreated.ToUniversalTime().ToString('o')
            }
            [pscustomobject]@{
                TimeCreatedUtc = $timeCreated
                LogName = $record.LogName
                ProviderName = $record.ProviderName
                Id = $record.Id
                Level = $record.LevelDisplayName
                RecordId = $record.RecordId
                Message = $message
                MessageTruncated = $truncated
            }
        }
        """, showsOutput: true);

    [McpServerTool(Name = McpToolIds.ListEventLogs, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List or search the Windows event logs of a server (Get-WinEvent -ListLog). Get fileId and serverId from read_connection_tree.")]
    public Task<McpPowerShellResult> ListEventLogsAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Log name, wildcards allowed, for example *PowerShell*.")] string namePattern = "*",
        [Description("Also return logs that have no records.")] bool includeEmpty = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(namePattern);
        return runner.RunAsync(context, McpToolIds.ListEventLogs, fileId, serverId, ListLogs,
            new Dictionary<string, object?> { ["NamePattern"] = namePattern, ["IncludeEmpty"] = includeEmpty },
            MaxLogs, cancellationToken);
    }

    [McpServerTool(Name = McpToolIds.ReadEventLog, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Read events from a Windows event log of a server, newest first (Get-WinEvent). Get fileId and serverId from read_connection_tree.
        Specify either logName, optionally with xPath, or filterXml. Filter by level, ID, provider and time inside xPath or filterXml.
        XPath examples:
        *[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]] (critical and error events of the last 24 hours)
        *[System[EventID=4624 and TimeCreated[@SystemTime>='2026-01-31T00:00:00.000Z' and @SystemTime<='2026-01-31T12:00:00.000Z']]]
        XML example:
        <QueryList><Query Id="0"><Select Path="System">*[System[Level=2]]</Select><Select Path="Application">*[System[Level=2]]</Select></Query></QueryList>
        """)]
    public Task<McpPowerShellResult> ReadEventLogAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Log name, for example System. Omit when using filterXml.")] string? logName = null,
        [Description("XPath filter for logName.")] string? xPath = null,
        [Description("Structured XML query (QueryList).")] string? filterXml = null,
        [Description("Maximum number of events to return, 1 to 1000.")] int maxEvents = 100,
        CancellationToken cancellationToken = default)
    {
        bool hasXml = !string.IsNullOrWhiteSpace(filterXml);
        if (hasXml == !string.IsNullOrWhiteSpace(logName) || (hasXml && !string.IsNullOrWhiteSpace(xPath)))
        {
            throw new McpException("Specify either logName, optionally with xPath, or filterXml.");
        }
        if (maxEvents is < 1 or > MaxEvents)
        {
            throw new McpException($"maxEvents must be between 1 and {MaxEvents}.");
        }
        return runner.RunAsync(context, McpToolIds.ReadEventLog, fileId, serverId, ReadLog,
            new Dictionary<string, object?> { ["LogName"] = logName, ["XPath"] = xPath, ["FilterXml"] = filterXml },
            maxEvents, cancellationToken);
    }
}
