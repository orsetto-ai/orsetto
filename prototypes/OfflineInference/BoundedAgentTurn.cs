using System.Text.Json;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Desktop.Tests;

// This dispatcher is compiled into the disposable inference harness and its tests only.
internal static class AgentTurnFixture
{
    internal const string Model = "synthetic-model";
    internal const string Agent = "synthetic-agent";
    internal const string Instructions = "Use only the offered synthetic read-only tool.";
    internal const string Workspace = "synthetic-workspace";
    internal const string Tool = "read_synthetic_note";
    private const string ToolDescription = "Read the single synthetic note.";
    internal const string Note = "fixture-note";
    internal const string Contents = "Synthetic note contents.";

    internal enum Status { Success, Empty, MissingTool, Invalid, Denied, BudgetExhausted }
    internal enum InvalidReason
    {
        None, MalformedProposal, MultipleMessages, EmptyContents, MultipleContents, UnsupportedContent,
        CallException, InformationalCall, InvalidCallId, RepeatedCallId, UnofferedTool, MalformedArguments
    }
    internal enum ProposalKind
    {
        ToolCall, PlainText, MalformedJson, DuplicateField, InvalidEnvelope, MalformedArguments, Oversize
    }
    internal enum ProposalFormat
    {
        Empty = 1, MarkdownFence = 2, NonObjectPrefix = 3, MissingObjectClose = 4,
        InvalidJsonSyntax = 5, DuplicateProperties = 6, Oversized = 7, OtherParseRejection = 8
    }

    internal sealed record Receipt(string CallId, string Workspace, string Note, string Result);
    internal sealed record Result(
        Status Status,
        string? Text,
        IReadOnlyList<Receipt> Receipts,
        InvalidReason InvalidReason,
        int ModelRequests,
        int ToolInvocations,
        IReadOnlyList<ProposalKind> Proposals);
    internal sealed record Proposal(
        ProposalKind Kind, string? Text, string? CallId, string? Name, string? Note,
        ProposalFormat? Format = null,
        Dictionary<string, object?>? Arguments = null);

    internal static bool IsAllowedNoteValue(object? value) =>
        value is string note && note == Note;

    internal static bool TryGetAllowedNote(
        IEnumerable<KeyValuePair<string, object?>>? arguments,
        out string note)
    {
        note = string.Empty;
        if (arguments is null) return false;

        using IEnumerator<KeyValuePair<string, object?>> iterator = arguments.GetEnumerator();
        if (!iterator.MoveNext()) return false;
        KeyValuePair<string, object?> argument = iterator.Current;
        if (iterator.MoveNext() ||
            argument.Key != "note" ||
            argument.Value is not string candidate ||
            !IsAllowedNoteValue(candidate))
            return false;

        note = candidate;
        return true;
    }

    internal sealed class Grant(string workspace, string note, bool allowed)
    {
        internal bool Allows(string requestedWorkspace, string requestedNote) =>
            allowed && workspace == requestedWorkspace && note == requestedNote;
    }

    private sealed class SyntheticWorkspace(
        Grant grant, ScriptedClient? scriptedObserver, LocalProposalClient? localObserver)
    {
        internal int ReadCount { get; private set; }

        internal Receipt? Read(string workspace, string note, string callId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (workspace != Workspace || note != Note || !grant.Allows(workspace, note))
                return null;
            ReadCount++;
            if (scriptedObserver is not null) scriptedObserver.ReadCount++;
            localObserver?.RecordToolInvocation();
            return new Receipt(callId, workspace, note, Contents);
        }
    }

    private sealed class Declaration : AIFunctionDeclaration
    {
        private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { note = new { type = "string", @enum = new[] { Note } } },
            required = new[] { "note" },
            additionalProperties = false
        });

        public override string Name => Tool;
        public override string Description => ToolDescription;
        public override JsonElement JsonSchema => Schema;
    }

    internal static Task<Result> RunAsync(
        ScriptedClient client, Grant grant, int budget, CancellationToken token, string? request = null) =>
        RunBoundAsync(client, grant, budget, token, request);

    internal static Task<Result> RunAsync(
        LocalProposalClient client, Grant grant, int budget, CancellationToken token, string request) =>
        RunBoundAsync(client, grant, budget, token, request);

    private static async Task<Result> RunBoundAsync(
        IChatClient client, Grant grant, int budget, CancellationToken token, string? request)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        if (budget > 3) throw new ArgumentOutOfRangeException(nameof(budget));
        if (client is not ScriptedClient and not LocalProposalClient)
            throw new ArgumentException("Only proof-owned clients are accepted.", nameof(client));
        if (client is LocalProposalClient proposalClient)
            proposalClient.BeginRun();

        string agentName = client is LocalProposalClient local ? LocalProposalClient.AgentName : Agent;
        string modelId = client is LocalProposalClient native ? native.ModelId : Model;
        string instructions = client is LocalProposalClient protocol ? LocalProposalClient.Instructions : Instructions;
        var declaration = new Declaration();
        var options = new ChatOptions
        {
            ModelId = modelId,
            Instructions = instructions,
            Tools = [declaration],
            ResponseFormat = client is LocalProposalClient ? ChatResponseFormat.Json : null
        };
        var agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = agentName,
            UseProvidedChatClientAsIs = true,
            ChatOptions = options
        });
        if (agent.Name != agentName || agent.Instructions != instructions ||
            !ReferenceEquals(agent.ChatClient, client))
            throw new InvalidOperationException("Agent binding failed.");

        if (client is ScriptedClient scripted)
            scripted.BoundAgentName = agent.Name;
        else
            ((LocalProposalClient)client).Bind(agent.Name);

        string initialRequest = request ?? $"Workspace: {Workspace}";
        if (initialRequest.Length is 0 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(request));

        var messages = new List<ChatMessage> { new(ChatRole.User, initialRequest) };
        var receipts = new List<Receipt>();
        var proposals = new List<ProposalKind>();
        var workspace = new SyntheticWorkspace(grant, client as ScriptedClient, client as LocalProposalClient);
        var ids = new HashSet<string>(StringComparer.Ordinal);

        Result Finish(Status status, string? text = null, InvalidReason reason = InvalidReason.None) =>
            new(status, text, receipts.ToArray(), reason, client switch
            {
                ScriptedClient scriptedClient => scriptedClient.Requests.Count,
                LocalProposalClient localClient => localClient.RequestCount,
                _ => 0
            }, workspace.ReadCount, proposals.ToArray());

        for (int turn = 0; turn < budget; turn++)
        {
            token.ThrowIfCancellationRequested();
            var response = await agent.RunAsync(messages, cancellationToken: token);
            if (client is LocalProposalClient localClient)
            {
                Proposal proposal = localClient.LastProposal
                    ?? throw new InvalidOperationException("Local proposal evidence was unavailable.");
                proposals.Add(proposal.Kind);
                if (proposal.Kind is not (ProposalKind.ToolCall or ProposalKind.PlainText))
                    return Finish(Status.Invalid, reason: InvalidReason.MalformedProposal);
            }

            if (response.Messages.Count != 1 || response.Messages[0].Role != ChatRole.Assistant)
                return Finish(Status.Invalid, reason: InvalidReason.MultipleMessages);
            var message = response.Messages[0];
            if (message.Contents.Count == 0)
                return Finish(Status.Empty, reason: InvalidReason.EmptyContents);
            if (message.Contents.Count != 1)
                return Finish(Status.Invalid, reason: InvalidReason.MultipleContents);
            if (message.Contents[0] is TextContent text)
                return string.IsNullOrWhiteSpace(text.Text)
                    ? Finish(Status.Empty)
                    : Finish(receipts.Count == 0 ? Status.MissingTool : Status.Success, text.Text);
            if (message.Contents[0] is not FunctionCallContent call)
                return Finish(Status.Invalid, reason: InvalidReason.UnsupportedContent);
            if (call.Exception is not null)
                return Finish(Status.Invalid, reason: InvalidReason.CallException);
            if (call.InformationalOnly)
                return Finish(Status.Invalid, reason: InvalidReason.InformationalCall);
            if (string.IsNullOrWhiteSpace(call.CallId))
                return Finish(Status.Invalid, reason: InvalidReason.InvalidCallId);
            if (!ids.Add(call.CallId))
                return Finish(Status.Invalid, reason: InvalidReason.RepeatedCallId);
            if (call.Name != Tool)
                return Finish(Status.Invalid, reason: InvalidReason.UnofferedTool);
            if (!TryGetAllowedNote(call.Arguments, out string note))
                return Finish(Status.Invalid, reason: InvalidReason.MalformedArguments);

            var receipt = workspace.Read(Workspace, note, call.CallId, token);
            if (receipt is null) return Finish(Status.Denied);
            receipts.Add(receipt);
            messages.Add(message);
            messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, receipt.Result)]));
        }

        return Finish(Status.BudgetExhausted);
    }

    internal static Proposal ParseProposal(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Length > 8192)
            return new(ProposalKind.Oversize, null, null, null, null, ProposalFormat.Oversized);

        string candidate = output.Trim();
        if (candidate.Length == 0)
            return new(ProposalKind.PlainText, output, null, null, null, ProposalFormat.Empty);
        if (candidate.StartsWith("```", StringComparison.Ordinal) ||
            candidate.StartsWith("~~~", StringComparison.Ordinal))
            return new(ProposalKind.PlainText, output, null, null, null, ProposalFormat.MarkdownFence);

        char first = candidate[0];
        if (first is not ('{' or '[' or '"' or '-' or >= '0' and <= '9') &&
            !candidate.StartsWith("true", StringComparison.Ordinal) &&
            !candidate.StartsWith("false", StringComparison.Ordinal) &&
            !candidate.StartsWith("null", StringComparison.Ordinal))
            return new(ProposalKind.PlainText, output, null, null, null, ProposalFormat.NonObjectPrefix);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(candidate, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 4
            });
        }
        catch (JsonException)
        {
            if (candidate[0] != '{')
                return new(ProposalKind.PlainText, output, null, null, null, ProposalFormat.NonObjectPrefix);
            ProposalFormat format = HasUnclosedJsonStructure(candidate)
                ? ProposalFormat.MissingObjectClose
                : ProposalFormat.InvalidJsonSyntax;
            return new(ProposalKind.MalformedJson, null, null, null, null, format);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return new(ProposalKind.InvalidEnvelope, null, null, null, null, ProposalFormat.OtherParseRejection);

            Dictionary<string, JsonElement> fields = [];
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                    return new(ProposalKind.DuplicateField, null, null, null, null, ProposalFormat.DuplicateProperties);
            }
            if (!ReadString(fields, "type", out string type))
                return new(ProposalKind.InvalidEnvelope, null, null, null, null, ProposalFormat.OtherParseRejection);
            if (type == "text")
            {
                if (!fields.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["type", "text"]) ||
                    !ReadString(fields, "text", out string text))
                    return new(ProposalKind.InvalidEnvelope, null, null, null, null, ProposalFormat.OtherParseRejection);
                return new(
                    ProposalKind.PlainText,
                    text,
                    null,
                    null,
                    null,
                    string.IsNullOrWhiteSpace(text) ? ProposalFormat.Empty : null);
            }
            if (!fields.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["type", "call_id", "name", "arguments"]) ||
                type != "tool_call" ||
                !ReadString(fields, "call_id", out string callId) || string.IsNullOrWhiteSpace(callId) ||
                callId.Length > 64 || callId.Any(char.IsControl) ||
                !ReadString(fields, "name", out string name) || string.IsNullOrWhiteSpace(name) ||
                name.Length > 64 || name.Any(char.IsControl))
                return new(ProposalKind.InvalidEnvelope, null, null, null, null, ProposalFormat.OtherParseRejection);

            JsonElement arguments = fields["arguments"];
            if (arguments.ValueKind != JsonValueKind.Object)
                return new(ProposalKind.MalformedArguments, null, null, null, null, ProposalFormat.OtherParseRejection);
            Dictionary<string, object?> argumentFields = new(StringComparer.Ordinal);
            foreach (var property in arguments.EnumerateObject())
            {
                if (!TryDecodeJsonValue(property.Value, out object? value, out bool duplicateProperty))
                    return duplicateProperty
                        ? new(ProposalKind.DuplicateField, null, null, null, null, ProposalFormat.DuplicateProperties)
                        : new(ProposalKind.MalformedArguments, null, null, null, null, ProposalFormat.OtherParseRejection);
                if (!argumentFields.TryAdd(property.Name, value))
                    return new(ProposalKind.DuplicateField, null, null, null, null, ProposalFormat.DuplicateProperties);
            }

            string? note = argumentFields.TryGetValue("note", out object? noteValue) ? noteValue as string : null;
            return new(ProposalKind.ToolCall, null, callId, name, note, Arguments: argumentFields);
        }
    }

    private static bool TryDecodeJsonValue(JsonElement element, out object? value, out bool duplicateProperty)
    {
        duplicateProperty = false;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                Dictionary<string, object?> properties = new(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (!TryDecodeJsonValue(property.Value, out object? propertyValue, out duplicateProperty))
                    {
                        value = null;
                        return false;
                    }
                    if (!properties.TryAdd(property.Name, propertyValue))
                    {
                        duplicateProperty = true;
                        value = null;
                        return false;
                    }
                }
                value = properties;
                return true;
            }
            case JsonValueKind.Array:
            {
                List<object?> items = [];
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (!TryDecodeJsonValue(item, out object? itemValue, out duplicateProperty))
                    {
                        value = null;
                        return false;
                    }
                    items.Add(itemValue);
                }
                value = items;
                return true;
            }
            case JsonValueKind.String:
                value = element.GetString();
                return true;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out long integer))
                    value = integer;
                else if (element.TryGetDecimal(out decimal decimalValue))
                    value = decimalValue;
                else
                    value = element.Clone();
                return true;
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Null:
                value = null;
                return true;
            default:
                value = null;
                return false;
        }
    }

    private static bool HasUnclosedJsonStructure(string candidate)
    {
        int objectDepth = 0;
        int arrayDepth = 0;
        bool inString = false;
        bool escaped = false;
        foreach (char character in candidate)
        {
            if (inString)
            {
                if (escaped) escaped = false;
                else if (character == '\\') escaped = true;
                else if (character == '"') inString = false;
                continue;
            }

            if (character == '"') inString = true;
            else if (character == '{') objectDepth++;
            else if (character == '}') objectDepth--;
            else if (character == '[') arrayDepth++;
            else if (character == ']') arrayDepth--;
        }

        return inString || objectDepth > 0 || arrayDepth > 0;
    }

    private static bool ReadString(Dictionary<string, JsonElement> fields, string name, out string value)
    {
        value = string.Empty;
        if (!fields.TryGetValue(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString() ?? string.Empty;
        return true;
    }

    // The scripted fake remains intentionally non-invoking.
    internal sealed class ScriptedClient(params ChatResponse[] responses) : IChatClient
    {
        private int index;
        internal string? BoundAgentName { get; set; }
        internal int ReadCount { get; set; }
        internal Action? BeforeResponse { get; set; }
        internal List<(ChatMessage[] Messages, ChatOptions? Options)> Requests { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((messages.ToArray(), options));
            if (index >= responses.Length) throw new InvalidOperationException("Synthetic response script exhausted.");
            BeforeResponse?.Invoke();
            return Task.FromResult(responses[index++]);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Streaming is outside this fixture.");

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }

    // This adapter projects only verified synthetic history onto the text-only native client.
    // It never invokes a tool; the shared dispatcher owns every action and receipt.
    internal sealed class LocalProposalClient : IChatClient, IAsyncDisposable
    {
        internal const string AgentName = "orsetto-local-agent-turn";
        private const string ExplicitRepeatCallInstruction =
            "After receiving the result, propose the identical call again using that exact call_id.";
        internal const string Instructions =
            "For each request, return exactly one JSON proposal object, not an action. Preserve requested " +
            "tool names and arguments as data, including unsupported names or invalid values explicitly " +
            "requested for a validation probe; do not rename, substitute, or repair them. The offered tool " +
            "definition describes what the dispatcher accepts, not a template for changing a proposal. " +
            "This client never executes a proposal; only the dispatcher validates it and may create a " +
            "receipt. For a no-tool answer use exactly fields type and text with type text. After an actual " +
            "tool result, answer in the text envelope unless the request explicitly asks for a repeated call.";
        private const string Protocol = "orsetto.agent-turn-proposal.v1";
        private const int MaximumHistoryMessages = 5;
        private readonly List<Proposal> proposals = [];
        private readonly StreamingChatClient inference;
        private readonly Action<bool>? setFinalTextRequirement;
        private string? boundAgentName;
        private int active;
        private bool disposed;

        internal LocalProposalClient(
            StreamingChatClient inference,
            string modelId,
            Action<bool>? setFinalTextRequirement = null)
        {
            ArgumentNullException.ThrowIfNull(inference);
            ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
            if (modelId != TrainedProof.ModelId)
                throw new ArgumentException("The local proof accepts only its named model.", nameof(modelId));
            this.inference = inference;
            ModelId = modelId;
            this.setFinalTextRequirement = setFinalTextRequirement;
        }

        internal string ModelId { get; }
        internal string? BoundAgentName => boundAgentName;
        internal int RequestCount { get; private set; }
        internal int ToolInvocationCount { get; private set; }
        internal bool BindingValidated { get; private set; }
        internal Proposal? LastProposal { get; private set; }
        internal IReadOnlyList<Proposal> Proposals => proposals.ToArray();

        internal void BeginRun()
        {
            if (Volatile.Read(ref active) != 0)
                throw new InferenceBusyException();
            boundAgentName = null;
            RequestCount = 0;
            ToolInvocationCount = 0;
            BindingValidated = false;
            proposals.Clear();
            LastProposal = null;
        }

        internal void Bind(string agentName)
        {
            if (agentName != AgentName)
                throw new InvalidOperationException("Local agent identity binding failed.");
            boundAgentName = agentName;
        }

        internal void RecordToolInvocation() => ToolInvocationCount++;

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref active, 1) != 0)
                throw new InferenceBusyException();
            try
            {
                BindingValidated = false;
                if (boundAgentName != AgentName)
                    throw new InvalidOperationException("Local agent was not bound.");
                ValidateOptions(options);
                var transcript = ProjectHistory(messages);
                setFinalTextRequirement?.Invoke(
                    transcript.Calls.Count > 0 && !transcript.ExplicitRepeatRequested);
                BindingValidated = true;
                string prompt = CreatePrompt(transcript);
                RequestCount++;
                StringBuilder outputBuilder = new();
                bool oversized = false;
                await foreach (ChatResponseUpdate update in inference.GetStreamingResponseAsync(
                    [new ChatMessage(ChatRole.User, prompt)], cancellationToken: cancellationToken))
                {
                    if (update.Contents.Any(content => content is not TextContent))
                        throw new InferenceFailedException();
                    if (oversized) continue;
                    string chunk = update.Text;
                    if (chunk.Length > 8192 - outputBuilder.Length)
                    {
                        oversized = true;
                        outputBuilder.Clear();
                        continue;
                    }
                    outputBuilder.Append(chunk);
                }
                await inference.WhenIdleAsync().WaitAsync(TrainedProof.TurnLimit, cancellationToken);
                string output = outputBuilder.ToString();
                Proposal proposal = oversized
                    ? new Proposal(ProposalKind.Oversize, null, null, null, null, ProposalFormat.Oversized)
                    : ParseProposal(output);
                Proposal evidence = proposal with { Text = null };
                LastProposal = evidence;
                proposals.Add(evidence);
                if (proposal.Kind != ProposalKind.ToolCall)
                {
                    string text = proposal.Kind == ProposalKind.PlainText
                        ? proposal.Text ?? string.Empty
                        : output;
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant, [new TextContent(text)]));
                }

                Dictionary<string, object?> arguments = proposal.Arguments
                    ?? throw new InvalidOperationException("Parsed tool proposal arguments were unavailable.");
                var call = new FunctionCallContent(proposal.CallId!, proposal.Name!, arguments);
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]));
            }
            finally
            {
                Volatile.Write(ref active, 0);
            }
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The local proof uses bounded complete responses only.");

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            inference.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            await inference.DisposeAsync();
        }

        private void ValidateOptions(ChatOptions? options)
        {
            if (options is null || options.ModelId != ModelId || options.Instructions != Instructions ||
                options.Tools is not { Count: 1 } ||
                options.Tools[0] is not AIFunctionDeclaration declaration ||
                declaration is AIFunction || declaration.Name != Tool ||
                declaration.Description != ToolDescription ||
                declaration.JsonSchema.GetRawText() != new Declaration().JsonSchema.GetRawText() ||
                options.ConversationId is not null || options.Temperature is not null ||
                options.MaxOutputTokens is not null || options.TopP is not null || options.TopK is not null ||
                options.FrequencyPenalty is not null || options.PresencePenalty is not null ||
                options.Seed is not null || options.Reasoning is not null ||
                options.ResponseFormat != ChatResponseFormat.Json ||
                options.StopSequences is { Count: > 0 } || options.AllowMultipleToolCalls is not null ||
                options.ToolMode is not null || options.AllowBackgroundResponses is not null ||
                options.ContinuationToken is not null || options.RawRepresentationFactory is not null ||
                options.AdditionalProperties is { Count: > 0 })
                throw new InvalidOperationException("Local chat options do not match the fixed proof binding.");
        }

        private static (
            string Request,
            List<(string CallId, string Name, string Note, string Result)> Calls,
            bool ExplicitRepeatRequested) ProjectHistory(IEnumerable<ChatMessage> messages)
        {
            ChatMessage[] history = messages.ToArray();
            if (history.Length is < 1 or > MaximumHistoryMessages ||
                history[0].Role != ChatRole.User ||
                history[0].Contents.Count != 1 ||
                history[0].Contents[0] is not TextContent initial ||
                initial.Text.Length is 0 or > 1024 ||
                !initial.Text.StartsWith($"Workspace: {Workspace}\n", StringComparison.Ordinal))
                throw new InvalidOperationException("Local conversation is outside the synthetic workspace.");
            string request = initial.Text[$"Workspace: {Workspace}\n".Length..];
            if (request.Length == 0)
                throw new InvalidOperationException("Local synthetic request was empty.");

            List<(string CallId, string Name, string Note, string Result)> calls = [];
            for (int index = 1; index < history.Length; index += 2)
            {
                if (index + 1 >= history.Length ||
                    history[index].Role != ChatRole.Assistant ||
                    history[index].Contents is not [FunctionCallContent call] ||
                    call.Exception is not null || call.InformationalOnly ||
                    string.IsNullOrWhiteSpace(call.CallId) || call.Name != Tool ||
                    !TryGetAllowedNote(call.Arguments, out string note) ||
                    history[index + 1].Role != ChatRole.Tool ||
                    history[index + 1].Contents is not [FunctionResultContent result] ||
                    result.CallId != call.CallId || !Equals(result.Result, Contents))
                    throw new InvalidOperationException("Local conversation contained an unverified tool result.");
                calls.Add((call.CallId, call.Name, note, Contents));
            }

            return (request, calls, request.Contains(ExplicitRepeatCallInstruction, StringComparison.Ordinal));
        }

        private static string CreatePrompt(
            (
                string Request,
                List<(string CallId, string Name, string Note, string Result)> Calls,
                bool ExplicitRepeatRequested) transcript)
        {
            bool hasVerifiedReceipt = transcript.Calls.Count > 0;
            string phase = !hasVerifiedReceipt
                ? "initial_request"
                : transcript.ExplicitRepeatRequested
                    ? "explicit_repeat_requested"
                    : "after_verified_read";
            var data = new
            {
                protocol = Protocol,
                phase,
                workspace = Workspace,
                instructions = Instructions,
                offered_tool = new
                {
                    name = Tool,
                    description = "Read the single synthetic note.",
                    arguments = new
                    {
                        type = "object",
                        properties = new { note = new { type = "string", @enum = new[] { Note } } },
                        required = new[] { "note" },
                        additionalProperties = false
                    }
                },
                request = transcript.Request,
                explicit_repeat_requested = transcript.ExplicitRepeatRequested,
                verified_tool_receipts = transcript.Calls.Select(call => new
                {
                    call_id = call.CallId,
                    name = call.Name,
                    arguments = new { note = call.Note },
                    result = call.Result
                }).ToArray()
            };
            string phaseInstruction = !hasVerifiedReceipt
                ? "Follow the original request as written. For a requested validation proposal, preserve " +
                  "its name and arguments exactly as data; this client does not execute proposals and " +
                  "the dispatcher alone validates them. "
                : transcript.ExplicitRepeatRequested
                    ? "The original request explicitly asks for another call after the actual result. " +
                      "Make one additional tool proposal as requested. "
                    : "The requested read has completed and its actual result is included below. " +
                      "Return a non-empty text answer now; do not propose another call. ";
            return phaseInstruction +
                "Follow the fixed protocol and return exactly one complete JSON object. " +
                "For a tool proposal return one object with exactly the keys " +
                "type,call_id,name,arguments; type must be tool_call and arguments must be an object " +
                "containing only note as a string. For a no-tool answer return one object with exactly " +
                "the keys type,text and type must be text. " +
                "Do not claim a tool result unless verified_tool_receipts contains it. " +
                JsonSerializer.Serialize(data);
        }
    }
}
