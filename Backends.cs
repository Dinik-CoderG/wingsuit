using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wingsuit;

using static Conversation;

// ---------------------------------------------------------------------------
// What the agent loop needs from any AI provider
// ---------------------------------------------------------------------------
internal sealed record ToolCall(string Id, string Name, JsonObject Input, JsonObject Raw);

/// <summary>One reply from the model. InputTokens excludes CachedTokens.</summary>
internal sealed record ModelTurn(string Text, List<ToolCall> Calls, string StopReason,
    long InputTokens, long OutputTokens, long CachedTokens);

internal sealed record ToolOutcome(ToolCall Call, string Text, Shot? Image, bool IsError);

internal interface IChatBackend
{
    void Begin(string systemPrompt, string task, Shot first);
    /// <summary>Adds a follow-up or an answer from the owner, after the model has finished a turn.</summary>
    void AddUserMessage(string text, Shot screen);
    Task<ModelTurn> SendAsync(Action<string> log, CancellationToken ct);
    void AddResults(IReadOnlyList<ToolOutcome> outcomes);
    /// <summary>
    /// 0 when the model gives coordinates in screenshot pixels; otherwise the top of the scale it
    /// uses (1000 = positions from 0 to 1000 across and down the screenshot, whatever its size).
    /// </summary>
    double CoordinateRange => 0;
}

internal enum BackendKind { Claude, OpenAiResponses, ChatCompletions }

/// <summary>A provider the user can pick. Models are suggestions; any model ID can be typed.</summary>
/// <param name="KeyUrl">Where the user creates an API key for this provider (empty if none).</param>
internal sealed record Provider(string Id, string Name, BackendKind Kind, string Url, bool NeedsKey, string[] Models, string KeyUrl = "")
{
    public static readonly Provider[] All =
    [
        new("claude", "Claude (Anthropic)", BackendKind.Claude, "https://api.anthropic.com/v1/messages", true,
            ["claude-sonnet-5-5", "claude-haiku-5-5", "claude-opus-5-5"], "https://platform.claude.com/settings/keys"),
        new("openai", "OpenAI", BackendKind.OpenAiResponses, "https://api.openai.com/v1/responses", true,
            ["gpt-6.1-terra", "gpt-6.1-sol"], "https://platform.openai.com/api-keys"),
        new("gemini", "Google Gemini", BackendKind.ChatCompletions,
            "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", true, ["gemini-3.8-flash"],
            "https://aistudio.google.com/apikey"),
        new("openrouter", "OpenRouter", BackendKind.ChatCompletions, "https://openrouter.ai/api/v1/chat/completions", true,
            ["~anthropic/claude-sonnet-latest", "~openai/gpt-sol-latest"], "https://openrouter.ai/keys"),
        new("ollama", "Ollama (local)", BackendKind.ChatCompletions, "http://localhost:11434/v1/chat/completions", false, []),
        new("lmstudio", "LM Studio (local)", BackendKind.ChatCompletions, "http://localhost:1234/v1/chat/completions", false, []),
        new("custom", "Custom (OpenAI-compatible)", BackendKind.ChatCompletions, "", false, []),
    ];

    public IChatBackend Create(string model, string? apiKey, string? customUrl)
    {
        string url = Id == "custom" ? (customUrl ?? "") : Url;
        return Kind switch
        {
            BackendKind.Claude => new ClaudeBackend(url, apiKey ?? "", model),
            BackendKind.OpenAiResponses => new OpenAiResponsesBackend(url, apiKey ?? "", model),
            _ => new ChatCompletionsBackend(url, apiKey, model, Name),
        };
    }
}

// ---------------------------------------------------------------------------
// Shared HTTP call with retry
// ---------------------------------------------------------------------------
internal static class Api
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(180) };

    public static async Task<JsonNode> PostAsync(string url, IEnumerable<(string Name, string Value)> headers,
        JsonObject body, string who, Action<string> log, CancellationToken ct)
    {
        string json = body.ToJsonString();
        int[] backoff = [2, 5, 10];
        for (int attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            foreach (var (name, value) in headers) req.Headers.TryAddWithoutValidation(name, value);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            HttpResponseMessage resp;
            try { resp = await Http.SendAsync(req, ct); }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Could not reach {who} at {url}: {ex.Message}");
            }

            using (resp)
            {
                string text = await resp.Content.ReadAsStringAsync(ct);
                if (resp.IsSuccessStatusCode)
                    return JsonNode.Parse(text) ?? throw new InvalidOperationException($"Empty reply from {who}.");

                int code = (int)resp.StatusCode;
                if ((code is 429 or 500 or 502 or 503 or 529) && attempt < backoff.Length)
                {
                    log($"   {who} is busy ({code}); retrying in {backoff[attempt]}s...");
                    await Task.Delay(TimeSpan.FromSeconds(backoff[attempt]), ct);
                    continue;
                }
                string hint = code switch
                {
                    429 => " The service, or this free model, is busy or has hit its rate limit. Wait a minute, or choose another model in Settings.",
                    402 => " The model you chose costs credits. Add credits with that provider, or choose a free model in Settings.",
                    401 or 403 => " Check the API key saved for this provider in Settings.",
                    404 => " Check the model name in Settings.",
                    _ => "",
                };
                throw new InvalidOperationException($"{who} API error {code}: {ErrorMessage(text)}{hint}");
            }
        }
    }

    /// <summary>Asks an OpenAI-compatible server which models it has. Returns an empty list if it cannot be reached.</summary>
    public static async Task<string[]> ListModelsAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var node = JsonNode.Parse(await Http.GetStringAsync(url, cts.Token));
            return (node?["data"]?.AsArray() ?? [])
                .Select(m => (string?)m?["id"]).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).ToArray();
        }
        catch { return []; }
    }

    /// <summary>Providers wrap errors differently: {"error":{"message"}}, {"error":"..."}, or [{"error":{...}}].</summary>
    internal static string ErrorMessage(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            if (node is JsonArray arr && arr.Count > 0) node = arr[0];
            var err = node?["error"];
            if (err is JsonObject o && (string?)o["message"] is { Length: > 0 } m) return m;
            if (err is JsonValue v) return v.ToString();
        }
        catch (JsonException) { }
        return text.Length > 600 ? text[..600] + "..." : text;
    }

    public static string DataUri(Shot s) => "data:image/jpeg;base64," + s.Base64Jpeg;
}

// ---------------------------------------------------------------------------
// The "computer" function offered to providers that have no built-in screen tool
// ---------------------------------------------------------------------------
internal static class GenericTool
{
    public const string Name = "computer";

    public const string Description =
        "Operate the Windows PC. Actions: screenshot; left_click, right_click, middle_click, double_click, " +
        "triple_click (coordinate; optional text = modifier keys to hold); mouse_move (coordinate); " +
        "left_click_drag (start_coordinate, coordinate); scroll (scroll_direction, scroll_amount, optional coordinate); " +
        "type (text); key (text = a key or combination such as Return, Tab, Escape, ctrl+s, alt+Tab, super+r; optional repeat); " +
        "hold_key (text, duration); wait (duration in seconds); zoom (region) for a close-up; cursor_position.";

    public static string Instructions(Shot s, bool scaleOf1000) => scaleOf1000
        ? $"""


        HOW TO ACT: call the `{Name}` function. You may call it several times in one reply for an obvious sequence.
        After your actions you receive a fresh screenshot.
        WHEN THE TASK IS DONE: reply with a short message and do NOT call the function. Never call `wait`
        or `screenshot` just to confirm that you have finished, and never as the last action of a turn:
        a fresh screenshot is sent to you automatically once the screen has stopped changing.
        COORDINATES: give every position as [x, y] on a 0 to 1000 scale relative to the screenshot:
        [0, 0] is the top-left corner, [1000, 1000] the bottom-right corner, [500, 500] the centre.
        Do not use pixels. Example: a button one tenth of the way across and nine tenths of the way down is [100, 900].
        """
        : $"""


        HOW TO ACT: call the `{Name}` function. You may call it several times in one reply for an obvious sequence.
        After your actions you receive a fresh screenshot.
        WHEN THE TASK IS DONE: reply with a short message and do NOT call the function. Never call `wait`
        or `screenshot` just to confirm that you have finished, and never as the last action of a turn:
        a fresh screenshot is sent to you automatically once the screen has stopped changing.
        COORDINATES: every screenshot is {s.Width} x {s.Height} pixels. A coordinate is [x, y] in pixels of that
        screenshot, with [0, 0] at the top-left corner. Do not use percentages or a 0-1000 scale.
        """;

    public static JsonObject Parameters(bool scaleOf1000 = false)
    {
        string unit = scaleOf1000 ? "on the 0-1000 scale" : "in screenshot pixels";
        static JsonObject Pair(string description) => new()
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["description"] = description,
        };
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["action"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(Actions.Order().Select(a => (JsonNode)a).ToArray()),
                },
                ["coordinate"] = Pair($"[x, y] {unit}"),
                ["start_coordinate"] = Pair("[x, y] where a drag starts"),
                ["region"] = Pair($"zoom only: [x0, y0, x1, y1] {unit}"),
                ["text"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "type: the text. key/hold_key: the key or combination. clicks/scroll: optional modifier keys to hold.",
                },
                ["scroll_direction"] = new JsonObject
                {
                    ["type"] = "string", ["enum"] = new JsonArray("up", "down", "left", "right"),
                },
                ["scroll_amount"] = new JsonObject { ["type"] = "number", ["description"] = "wheel clicks" },
                ["duration"] = new JsonObject { ["type"] = "number", ["description"] = "seconds" },
                ["repeat"] = new JsonObject { ["type"] = "number", ["description"] = "key only: times to press" },
            },
            ["required"] = new JsonArray("action"),
        };
    }

    /// <summary>Function arguments arrive as a JSON string (or, from some local servers, an object).</summary>
    public static JsonObject ParseArguments(JsonNode? args)
    {
        try
        {
            if (args is JsonObject o) return (JsonObject)o.DeepClone();
            if (args is not null && JsonNode.Parse(args.GetValue<string>()) is JsonObject parsed) return parsed;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
        return [];
    }
}

// ---------------------------------------------------------------------------
// Claude: Anthropic Messages API with the built-in computer-use toolset
// ---------------------------------------------------------------------------
internal sealed class ClaudeBackend(string url, string apiKey, string model) : IChatBackend
{
    private const string ApiVersion = "2023-06-01";
    private const string ToolType = "computer_toolset_20260801";

    private readonly JsonArray _messages = [];
    private string _system = "";

    private static JsonObject ImageBlock(Shot s) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = s.Base64Jpeg },
    };

    public void Begin(string systemPrompt, string task, Shot first)
    {
        _system = systemPrompt;
        _messages.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray { TextBlock(task), ImageBlock(first) },
        });
    }

    public void AddUserMessage(string text, Shot screen)
    {
        // After a pause the last message is already ours (the step results). The API wants
        // turns to alternate, so add to that message instead of starting another one.
        if (_messages.Count > 0 && (string?)_messages[^1]?["role"] == "user" && _messages[^1]!["content"] is JsonArray last)
        {
            last.Add(TextBlock(text));
            last.Add(ImageBlock(screen));
            return;
        }
        _messages.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray { TextBlock(text), ImageBlock(screen) },
        });
    }

    public async Task<ModelTurn> SendAsync(Action<string> log, CancellationToken ct)
    {
        MoveCacheBreakpoint(_messages);
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 2048,
            ["system"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text", ["text"] = _system,
                    ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
                },
            },
            ["tools"] = new JsonArray { new JsonObject { ["type"] = ToolType } },
            ["messages"] = _messages.DeepClone(),
        };
        var resp = await Api.PostAsync(url, [("x-api-key", apiKey), ("anthropic-version", ApiVersion)], body, "Claude", log, ct);

        var content = resp["content"]?.AsArray() ?? [];
        // Earlier turns are passed back exactly as received (see the note in Conversation.cs).
        _messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });

        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        foreach (var block in content)
        {
            string? type = (string?)block?["type"];
            if (type == "text") text.AppendLine(((string?)block!["text"] ?? "").Trim());
            else if (type == "tool_use")
            {
                var raw = block!.AsObject();
                calls.Add(new ToolCall((string?)raw["id"] ?? "", (string?)raw["name"] ?? "",
                    raw["input"] as JsonObject ?? [], raw));
            }
        }
        var usage = resp["usage"];
        return new ModelTurn(text.ToString().Trim(), calls, (string?)resp["stop_reason"] ?? "",
            (long?)usage?["input_tokens"] ?? 0, (long?)usage?["output_tokens"] ?? 0,
            (long?)usage?["cache_read_input_tokens"] ?? 0);
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes)
    {
        var results = new JsonArray();
        Shot? loose = null;
        foreach (var o in outcomes)
        {
            var content = new JsonArray { TextBlock(o.Text) };
            // The API refuses a picture inside a result that is marked as an error, so the screenshot
            // taken after a skipped or failed step is sent as a separate picture after the results.
            if (o.Image is not null && o.IsError) loose = o.Image;
            else if (o.Image is not null) content.Add(ImageBlock(o.Image));
            var result = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = o.Call.Id, ["content"] = content };
            // The toolset API requires the result to echo the toolset the tool_use came from.
            if (o.Call.Raw["toolset_name"] is JsonNode toolset) result["toolset_name"] = toolset.DeepClone();
            if (o.IsError) result["is_error"] = true;
            results.Add(result);
        }
        if (loose is not null)
        {
            results.Add(TextBlock("Screenshot taken after the steps above:"));
            results.Add(ImageBlock(loose));
        }
        _messages.Add(new JsonObject { ["role"] = "user", ["content"] = results });
    }
}

// ---------------------------------------------------------------------------
// OpenAI: Responses API. Current GPT models accept tool calls only on this API.
// The conversation is chained with previous_response_id, so each call uploads
// only the new results and screenshot. OpenAI keeps the chained responses on
// its servers for this to work.
// ---------------------------------------------------------------------------
internal sealed class OpenAiResponsesBackend(string url, string apiKey, string model) : IChatBackend
{
    private JsonArray _pending = [];
    private string _instructions = "";
    private string? _previousId;

    private static JsonObject UserMessage(string text, IEnumerable<Shot> images)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "input_text", ["text"] = text } };
        foreach (var s in images)
            content.Add(new JsonObject { ["type"] = "input_image", ["image_url"] = Api.DataUri(s) });
        return new JsonObject { ["role"] = "user", ["content"] = content };
    }

    public void Begin(string systemPrompt, string task, Shot first)
    {
        _instructions = systemPrompt + GenericTool.Instructions(first, scaleOf1000: false);
        _pending.Add(UserMessage(task, [first]));
    }

    public void AddUserMessage(string text, Shot screen) => _pending.Add(UserMessage(text, [screen]));

    public async Task<ModelTurn> SendAsync(Action<string> log, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["instructions"] = _instructions,
            ["input"] = _pending.DeepClone(),
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "function", ["name"] = GenericTool.Name, ["description"] = GenericTool.Description,
                    ["parameters"] = GenericTool.Parameters(), ["strict"] = false,
                },
            },
        };
        if (_previousId is not null) body["previous_response_id"] = _previousId;

        var resp = await Api.PostAsync(url, [("Authorization", "Bearer " + apiKey)], body, "OpenAI", log, ct);
        _previousId = (string?)resp["id"] ?? _previousId;
        _pending = [];

        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        foreach (var item in resp["output"]?.AsArray() ?? [])
        {
            string? type = (string?)item?["type"];
            if (type == "message")
            {
                foreach (var part in item!["content"]?.AsArray() ?? [])
                    if ((string?)part?["type"] == "output_text") text.AppendLine(((string?)part!["text"] ?? "").Trim());
                    else if ((string?)part?["type"] == "refusal") text.AppendLine(((string?)part!["refusal"] ?? "").Trim());
            }
            else if (type == "function_call")
            {
                var raw = item!.AsObject();
                calls.Add(new ToolCall((string?)raw["call_id"] ?? "", (string?)raw["name"] ?? "",
                    GenericTool.ParseArguments(raw["arguments"]), raw));
            }
        }

        var usage = resp["usage"];
        long input = (long?)usage?["input_tokens"] ?? 0;
        long cached = (long?)usage?["input_tokens_details"]?["cached_tokens"] ?? 0;
        return new ModelTurn(text.ToString().Trim(), calls, (string?)resp["status"] ?? "",
            Math.Max(0, input - cached), (long?)usage?["output_tokens"] ?? 0, cached);
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes)
    {
        foreach (var o in outcomes)
            _pending.Add(new JsonObject
            {
                ["type"] = "function_call_output", ["call_id"] = o.Call.Id,
                ["output"] = o.IsError ? "ERROR: " + o.Text : o.Text,
            });
        var shots = outcomes.Where(o => o.Image is not null).Select(o => o.Image!).ToList();
        if (shots.Count > 0)
            _pending.Add(UserMessage($"Screenshot after your actions ({shots[^1].Width} x {shots[^1].Height} pixels).", shots));
    }
}

// ---------------------------------------------------------------------------
// Everything that speaks the OpenAI "chat completions" format:
// Gemini, OpenRouter, Ollama, LM Studio and custom servers.
// ---------------------------------------------------------------------------
internal sealed class ChatCompletionsBackend(string url, string? apiKey, string model, string who) : IChatBackend
{
    private readonly JsonArray _messages = [];
    private int _callCounter;

    // Most open and smaller vision models are trained to point on a 0-1000 scale and ignore
    // requests for pixels (a live test clicked the taskbar instead of a button for that reason).
    // Capable models follow either instruction, so everything on this adapter uses 0-1000.
    public double CoordinateRange => 1000;

    private static JsonObject UserMessage(string text, IEnumerable<Shot> images)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        foreach (var s in images)
            content.Add(new JsonObject
            {
                ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Api.DataUri(s) },
            });
        return new JsonObject { ["role"] = "user", ["content"] = content };
    }

    public void Begin(string systemPrompt, string task, Shot first)
    {
        _messages.Add(new JsonObject { ["role"] = "system", ["content"] = systemPrompt + GenericTool.Instructions(first, scaleOf1000: true) });
        _messages.Add(UserMessage(task, [first]));
    }

    public void AddUserMessage(string text, Shot screen)
    {
        _messages.Add(UserMessage(text, [screen]));
        TrimOldChatImages(_messages);
    }

    public async Task<ModelTurn> SendAsync(Action<string> log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("No server address is set for this provider. Use the \"API key...\" button to enter it.");

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = _messages.DeepClone(),
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = GenericTool.Name, ["description"] = GenericTool.Description,
                        ["parameters"] = GenericTool.Parameters(scaleOf1000: true),
                    },
                },
            },
            ["tool_choice"] = "auto",
            // Without this, some services assume the model's maximum (65,536 on OpenRouter) and
            // refuse the request unless the account can afford that much. A step never needs it.
            ["max_tokens"] = 4096,
        };
        var headers = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(apiKey)) headers.Add(("Authorization", "Bearer " + apiKey));

        var resp = await Api.PostAsync(url, headers, body, who, log, ct);
        var choice = resp["choices"]?[0];
        if (choice?["message"] is not JsonObject received)
            throw new InvalidOperationException($"{who} returned no message. Check that the model name is correct.");

        // Keep the reply exactly as received: some providers attach hidden fields
        // (for example Gemini's thought signatures) that must be sent back unchanged.
        var message = (JsonObject)received.DeepClone();
        message["role"] = "assistant";

        var calls = new List<ToolCall>();
        if (message["tool_calls"] is JsonArray toolCalls)
        {
            foreach (var tc in toolCalls)
            {
                if (tc is not JsonObject raw) continue;
                string id = (string?)raw["id"] ?? "";
                if (id.Length == 0) raw["id"] = id = $"call_{++_callCounter}";   // some local servers omit ids
                var fn = raw["function"];
                calls.Add(new ToolCall(id, (string?)fn?["name"] ?? "", GenericTool.ParseArguments(fn?["arguments"]), raw));
            }
        }
        _messages.Add(message);

        var usage = resp["usage"];
        long input = (long?)usage?["prompt_tokens"] ?? 0;
        long cached = (long?)usage?["prompt_tokens_details"]?["cached_tokens"] ?? 0;
        return new ModelTurn(ContentText(message["content"]), calls, (string?)choice["finish_reason"] ?? "",
            Math.Max(0, input - cached), (long?)usage?["completion_tokens"] ?? 0, cached);
    }

    private static string ContentText(JsonNode? content)
    {
        if (content is JsonValue v) return v.ToString().Trim();
        if (content is JsonArray parts)
            return string.Join("\n", parts.Select(p => (string?)p?["text"]).Where(t => !string.IsNullOrWhiteSpace(t))).Trim();
        return "";
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes)
    {
        foreach (var o in outcomes)
            _messages.Add(new JsonObject
            {
                ["role"] = "tool", ["tool_call_id"] = o.Call.Id,
                ["content"] = o.IsError ? "ERROR: " + o.Text : o.Text,
            });
        // Tool messages cannot carry images in this format, so the screenshot follows as a user message.
        var shots = outcomes.Where(o => o.Image is not null).Select(o => o.Image!).ToList();
        if (shots.Count > 0)
            _messages.Add(UserMessage("Screenshot after your actions. Positions are on the 0-1000 scale.", shots));
        TrimOldChatImages(_messages);
    }
}
