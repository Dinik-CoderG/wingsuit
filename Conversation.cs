using System.Text.Json.Nodes;

namespace Wingsuit;

/// <summary>
/// Pure helpers for the conversation sent to the model. No Windows dependencies,
/// so they can be unit-tested anywhere.
/// </summary>
internal static class Conversation
{
    internal static readonly HashSet<string> Actions =
    [
        "screenshot", "zoom", "cursor_position", "wait", "mouse_move", "scroll",
        "left_click", "right_click", "middle_click", "double_click", "triple_click",
        "left_click_drag", "left_mouse_down", "left_mouse_up", "type", "key", "hold_key",
    ];

    /// <summary>
    /// The current toolset sends each action as its own tool name ("left_click").
    /// Older versions send name "computer" with an "action" field. Accept both.
    /// </summary>
    internal static string ResolveAction(string name, JsonObject input)
    {
        if ((string?)input["action"] is { Length: > 0 } a) return a;
        if (Actions.Contains(name)) return name;
        foreach (var sep in new[] { '.', ':', '/' })
        {
            int i = name.LastIndexOf(sep);
            if (i >= 0 && Actions.Contains(name[(i + 1)..])) return name[(i + 1)..];
        }
        if (name.StartsWith("computer_") && Actions.Contains(name[9..])) return name[9..];
        return name;
    }

    internal static JsonObject TextBlock(string text) => new() { ["type"] = "text", ["text"] = text };


    // Note: earlier turns are never edited or trimmed. The model's "thinking" blocks are
    // cryptographically bound to the conversation before them, so changing an old
    // screenshot makes the API reject the request. Prompt caching keeps old turns cheap.

    /// <summary>Marks the end of the latest user turn as the cache point, so earlier turns are not re-read at full price.</summary>
    internal static void MoveCacheBreakpoint(JsonArray messages)
    {
        foreach (var m in messages)
            if (m?["content"] is JsonArray content)
                foreach (var block in content)
                    (block as JsonObject)?.Remove("cache_control");

        if (messages.Count > 0 && messages[^1]?["content"] is JsonArray last && last.Count > 0 && last[^1] is JsonObject tail)
            tail["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
    }

    /// <summary>
    /// For the chat-completions format only (Gemini, OpenRouter, local models): once more than
    /// <paramref name="max"/> screenshots have built up, replace all but the newest
    /// <paramref name="keep"/> with a text placeholder. This keeps requests small, which matters
    /// most for local models with short context windows.
    /// </summary>
    internal static void TrimOldChatImages(JsonArray messages, int max = 6, int keep = 3)
    {
        var slots = new List<(JsonArray arr, int index)>();
        foreach (var m in messages)
        {
            if ((string?)m?["role"] != "user" || m!["content"] is not JsonArray content) continue;
            for (int i = 0; i < content.Count; i++)
                if ((string?)content[i]?["type"] == "image_url") slots.Add((content, i));
        }
        if (slots.Count <= max) return;
        for (int k = 0; k < slots.Count - keep; k++)
            slots[k].arr[slots[k].index] = TextBlock("[older screenshot removed]");
    }

    /// <summary>
    /// Speech recognition sometimes gets stuck and repeats a phrase dozens of times.
    /// If the text ends in the same phrase repeated four or more times, keep it once.
    /// </summary>
    internal static string CollapseRepeats(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 4) return text;
        var norm = words.Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant()).ToArray();

        for (int start = 0; start <= words.Length - 4; start++)
        {
            int tail = words.Length - start;
            for (int period = 1; period <= tail / 4; period++)
            {
                bool repeats = true;
                for (int i = start + period; i < words.Length && repeats; i++)
                    repeats = norm[i] == norm[i - period];
                if (!repeats) continue;
                var kept = words.Take(start + period).ToArray();
                kept[^1] = kept[^1].TrimEnd(',', ';');
                return string.Join(' ', kept);
            }
        }
        return text;
    }

    /// <summary>
    /// Splits text to type into its body and the number of line breaks at its very end.
    /// Those trailing breaks mean "then press Enter", and are pressed as real keys (at most 3).
    /// </summary>
    internal static (string Body, int Enters) SplitTrailingEnters(string text)
    {
        string normal = text.Replace("\r\n", "\n");
        string body = normal.TrimEnd('\n');
        return (body, Math.Min(normal.Length - body.Length, 3));
    }
}
