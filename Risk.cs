using System.Text.Json.Nodes;

namespace Wingsuit;

internal enum StepRisk
{
    /// <summary>Harmless: runs without asking in Smart mode.</summary>
    Auto,
    /// <summary>Harmless only if the Windows Run dialog is the window in front (checked just before it runs).</summary>
    AutoIfRunDialog,
    /// <summary>Could change, send or delete something: needs approval.</summary>
    Ask,
}

/// <summary>
/// Decides which actions are safe to run without approval in Smart mode.
/// Deliberately conservative: anything not on a short allow-list asks.
/// It judges the action itself; it cannot know what typing or Enter will trigger, so those ask
/// (except launching a known app from the Run dialog). Clicks run without asking: a position on
/// screen tells the owner nothing. The agent separately asks before a click on a control whose
/// name suggests sending, paying or deleting (see IsSensitiveLabel).
/// Pure logic with no Windows dependencies, so it can be unit-tested anywhere.
/// </summary>
internal static class Risk
{
    private static readonly HashSet<string> Looking =
        ["screenshot", "zoom", "cursor_position", "wait", "mouse_move", "scroll"];

    /// <summary>Programs that may be launched from the Run dialog without asking.</summary>
    internal static readonly HashSet<string> SafePrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad", "calc", "mspaint", "wordpad", "write", "explorer", "charmap", "snippingtool", "taskmgr",
        "msedge", "chrome", "firefox", "winword", "excel", "powerpnt", "onenote", "outlook", "ms-settings:",
    };

    private static readonly HashSet<string> SafeKeys = BuildSafeKeys();

    private static HashSet<string> BuildSafeKeys()
    {
        var set = new HashSet<string>
        {
            "super", "super+r", "super+d", "super+e", "alt+tab", "alt+shift+tab", "ctrl+tab", "ctrl+shift+tab",
            "ctrl+n", "ctrl+t", "ctrl+a", "ctrl+c", "ctrl+f", "ctrl+l", "esc", "tab", "shift+tab",
        };
        foreach (var nav in new[] { "up", "down", "left", "right", "home", "end", "pageup", "pagedown" })
            foreach (var prefix in new[] { "", "shift+", "ctrl+", "ctrl+shift+" })
                set.Add(prefix + nav);
        return set;
    }

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["control"] = "ctrl", ["controll"] = "ctrl", ["controlr"] = "ctrl", ["altl"] = "alt", ["altr"] = "alt",
        ["shiftl"] = "shift", ["shiftr"] = "shift", ["win"] = "super", ["windows"] = "super", ["cmd"] = "super",
        ["meta"] = "super", ["superl"] = "super", ["return"] = "enter", ["kpenter"] = "enter", ["escape"] = "esc",
        ["prior"] = "pageup", ["next"] = "pagedown", ["del"] = "delete",
    };

    private static readonly string[] ModifierOrder = ["ctrl", "alt", "shift", "super"];

    private static readonly HashSet<string> Clicks =
        ["left_click", "right_click", "middle_click", "double_click", "triple_click"];

    public static bool IsLooking(string action) => Looking.Contains(action);

    /// <summary>True for a plain click of any kind (not a drag or a held button).</summary>
    public static bool IsClick(string action) => Clicks.Contains(action);

    /// <summary>True for keys that only move around (arrows, Tab, Alt+Tab...), which never need approval.</summary>
    public static bool IsSafeKey(string? combo) => SafeKeys.Contains(Canonical(combo));

    /// <summary>"Control_L+Shift+Page_Up" -> "ctrl+shift+pageup".</summary>
    internal static string Canonical(string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return "";
        if (combo.Trim() == "+") return "plus";
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant().Replace("_", "").Replace("-", ""))
            .Select(p => Aliases.GetValueOrDefault(p, p))
            .ToList();
        var mods = ModifierOrder.Where(parts.Contains).ToList();
        var keys = parts.Where(p => !ModifierOrder.Contains(p)).ToList();
        return string.Join("+", mods.Concat(keys));
    }

    public static StepRisk[] Classify(IReadOnlyList<(string Action, JsonObject Input)> steps)
    {
        var risk = new StepRisk[steps.Count];
        for (int i = 0; i < steps.Count; i++)
        {
            var (action, input) = steps[i];
            if (Looking.Contains(action) || Clicks.Contains(action)) risk[i] = StepRisk.Auto;
            else if (action == "key" && SafeKeys.Contains(Canonical((string?)input["text"]))) risk[i] = StepRisk.Auto;
            else risk[i] = StepRisk.Ask;
        }

        // Launching a known app: Win+R, type its name, Enter.
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Action != "key" || Canonical((string?)steps[i].Input["text"]) != "super+r") continue;

            int t = NextNonWait(steps, i);
            if (t < 0 || steps[t].Action != "type" || !IsSafeProgram((string?)steps[t].Input["text"])) continue;
            risk[t] = StepRisk.AutoIfRunDialog;

            int e = NextNonWait(steps, t);
            if (e >= 0 && steps[e].Action == "key" && Canonical((string?)steps[e].Input["text"]) == "enter"
                && Repeat(steps[e].Input) <= 1)
                risk[e] = StepRisk.AutoIfRunDialog;
        }
        return risk;
    }

    private static double Repeat(JsonObject input) =>
        input["repeat"] is { } n && double.TryParse(n.ToString(), out var d) ? d : 1;

    private static int NextNonWait(IReadOnlyList<(string Action, JsonObject Input)> steps, int after)
    {
        for (int i = after + 1; i < steps.Count; i++)
            if (steps[i].Action != "wait") return i;
        return -1;
    }

    internal static bool IsSafeProgram(string? text)
    {
        if (text is null) return false;
        string name = text.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return SafePrograms.Contains(name);
    }

    private static readonly System.Text.RegularExpressions.Regex Sensitive = new(
        @"\b(send|delete|remove|erase|discard|pay|buy|purchase|checkout|check\s?out|place\s+order|order\s+now|submit|" +
        @"transfer|withdraw|publish|post|uninstall|format|sign\s?out|log\s?out|reset|donate|subscribe|unsubscribe|confirm|" +
        @"empty\s+recycle\s+bin|permanently)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// True if a control's name suggests it commits, sends, spends or destroys something.
    /// English words only: a control labelled in another language, or with an icon and no name, is not caught.
    /// </summary>
    internal static bool IsSensitiveLabel(string? label) =>
        !string.IsNullOrWhiteSpace(label) && label.Length <= 80 && Sensitive.IsMatch(label);
}
