using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Security.Cryptography;
using System.Text;

namespace YACMan.App.Mcp;

internal static class McpApproval
{
    private const string ApprovalKey = "approval";

    // The message must describe the targets and inputs: an approval is only valid for that exact message.
    public static void Require(RequestContext<CallToolRequestParams> context, string message)
    {
        McpServer server = context.Server;
        if (!server.IsMrtrSupported || server.ClientCapabilities?.Elicitation?.Form is null)
        {
            throw new McpException("This tool requires client form elicitation approval.");
        }
        string state = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(message)));
        if (context.Params.InputResponses?.TryGetValue(ApprovalKey, out InputResponse? response) is not true)
        {
            // The client asks the user and then repeats this call with the answer (MRTR).
            throw new InputRequiredException(inputRequests: new Dictionary<string, InputRequest>
            {
                [ApprovalKey] = InputRequest.ForElicitation(new ElicitRequestParams
                {
                    Message = message,
                    RequestedSchema = new ElicitRequestParams.RequestSchema { Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>() }
                })
            }, requestState: state);
        }
        if (response.Deserialize(InputResponse.ElicitResultJsonTypeInfo)?.IsAccepted is not true)
        {
            throw new McpException("The request was not approved.");
        }
        if (context.Params.RequestState != state)
        {
            throw new McpException("The target or inputs changed while waiting for approval. Call the tool again.");
        }
    }
}
