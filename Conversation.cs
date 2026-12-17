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
    /// <summary>
    /// A speech model sometimes says the whole command twice ("Open a new tab. Open a new tab.").
    /// If the second half repeats the first, keep one copy.
    /// </summary>
    internal static string CollapseDoubled(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 6 || words.Length % 2 != 0) return text;
        int half = words.Length / 2;
        static string Norm(string w) => new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        for (int i = 0; i < half; i++)
            if (Norm(words[i]) != Norm(words[half + i])) return text;
        return string.Join(' ', words.Take(half));
    }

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

/// <summary>
/// For hands-free listening: fed the loudness of each short slice of microphone audio, it decides
/// when someone has started speaking and when they have paused long enough to be finished.
/// It adapts to steady background noise, and ignores brief sounds such as a key click or a cough.
/// </summary>
internal sealed class SpeechGate
{
    public const double StartSeconds = 0.1;        // this much continuous sound counts as the start of speech
    public const double MinSpeechSeconds = 0.35;   // less sound than this in total is a noise, not a command
    public const double PauseSeconds = 1.2;        // a pause this long ends the command; shorter cuts people off mid-sentence

    private double _floor = 0.004;                 // running estimate of the room's background level
    private double _loudRun, _loudTotal, _quietRun;

    /// <summary>True from the moment speech is detected until the command ends or is discarded.</summary>
    public bool Speaking { get; private set; }

    /// <summary>True once speech was followed by a long enough pause. Stays true until Reset.</summary>
    public bool Finished { get; private set; }

    public double Threshold => Math.Max(0.012, _floor * 3.5);

    /// <param name="level">Loudness (RMS, 0 to 1) of the slice.</param>
    /// <param name="seconds">Length of the slice.</param>
    public void Feed(double level, double seconds)
    {
        if (Finished) return;
        bool loud = level > Threshold;
        // Follow quiet moments quickly and loud ones very slowly, so a steady hum stops counting as speech.
        _floor = loud ? _floor * 0.9995 + level * 0.0005 : _floor * 0.95 + level * 0.05;

        if (!Speaking)
        {
            _loudRun = loud ? _loudRun + seconds : 0;
            if (_loudRun >= StartSeconds) { Speaking = true; _loudTotal = _loudRun; _quietRun = 0; }
            return;
        }
        if (loud) { _loudTotal += seconds; _quietRun = 0; return; }
        _quietRun += seconds;
        if (_quietRun < PauseSeconds) return;
        if (_loudTotal >= MinSpeechSeconds) Finished = true;
        else Reset();                               // a click or a cough: keep waiting
    }

    public void Reset()
    {
        Speaking = Finished = false;
        _loudRun = _loudTotal = _quietRun = 0;
    }
}

internal static class NoiseText
{
    // Phrases a speech model tends to produce from background noise rather than from a real command.
    private static readonly HashSet<string> Phantom = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "you", "thank you", "thanks", "thank you very much", "thanks for watching", "thank you for watching",
        "bye", "bye bye", "okay", "ok", "so", "the", "uh", "um", "hmm", "yeah", "oh", "music", "applause",
    };

    private static readonly HashSet<string> StopPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "stop listening", "stop hearing", "stop listening now", "stop listening please", "please stop listening",
        "stop the listening", "listening off", "turn off listening", "stop the mic", "mic off",
    };

    private static string Words(string text)
    {
        string t = new string(text.Where(c => char.IsLetter(c) || c == ' ').ToArray()).Trim();
        while (t.Contains("  ")) t = t.Replace("  ", " ");
        return t;
    }

    /// <summary>True when the owner has asked, by voice, for hands-free listening to stop.</summary>
    public static bool IsStopListening(string text)
    {
        string t = Words(text);
        if (StopPhrases.Contains(t)) return true;
        // Allow a filler word in front: "ugh, stop hearing", "okay stop listening".
        int space = t.IndexOf(' ');
        return space > 0 && space <= 5 && StopPhrases.Contains(t[(space + 1)..]);
    }

    /// <summary>True when hands-free listening should ignore this text instead of acting on it.</summary>
    public static bool IsPhantom(string text)
    {
        string t = new string(text.Where(c => char.IsLetter(c) || c == ' ').ToArray()).Trim();
        while (t.Contains("  ")) t = t.Replace("  ", " ");
        return Phantom.Contains(t);
    }
}

/// <summary>
/// Decides when the screen has stopped changing, from a series of "how different is this frame"
/// numbers. Used so the agent looks as soon as the screen is ready instead of waiting a fixed time.
/// </summary>
internal sealed class SettleTracker
{
    public const double Threshold = 0.6;     // average change per colour value (0 to 255) that counts as movement
    private readonly int _minMs, _stillNeeded;
    private bool _changed;
    private int _still;

    /// <param name="waitForChange">First wait for something to change (an app opening), then for it to stop.</param>
    /// <param name="minMs">Never report "settled" earlier than this.</param>
    public SettleTracker(bool waitForChange, int minMs, int stillNeeded = 2)
    {
        _changed = !waitForChange;
        _minMs = minMs;
        _stillNeeded = stillNeeded;
    }

    /// <summary>Feed one new frame's differences. Returns true once the screen counts as settled.</summary>
    public bool Feed(double fromFirst, double fromPrevious, long elapsedMs)
    {
        if (!_changed)
        {
            if (fromFirst > Threshold) { _changed = true; _still = 0; }
            return false;
        }
        if (fromPrevious > Threshold) { _still = 0; return false; }
        return ++_still >= _stillNeeded && elapsedMs >= _minMs;
    }
}

/// <summary>
/// Decides when something that was started (a page load, an app opening a document) has finished,
/// from three live signals instead of a fixed time: the screen changing, data arriving from the
/// network, and the window title changing. It is done once all three have been quiet for a moment,
/// so a fast connection is read quickly and a slow one is given the time it needs.
/// </summary>
internal sealed class LoadTracker
{
    public const int QuietMs = 500;          // a signal must be quiet this long to count as finished
    public const int MotionOnlyMs = 2500;    // the screen moving this long with no data arriving is a video or animation
    public const int EitherMs = 3000;        // after this long, quiet data is enough even if the screen moves
    private readonly int _minMs, _noStartMs;
    private bool _started;
    private long _lastScreen, _lastData;

    /// <summary>True if it stopped waiting while the screen was still moving.</summary>
    public bool StillMoving { get; private set; }

    /// <param name="minMs">Never report "finished" earlier than this.</param>
    /// <param name="noStartMs">If nothing at all happens for this long, there is nothing to wait for.</param>
    public LoadTracker(int minMs, int noStartMs)
    {
        _minMs = minMs;
        _noStartMs = noStartMs;
    }

    /// <summary>Feed one check. Returns true once loading counts as finished.</summary>
    public bool Feed(bool screenChanged, bool networkBusy, bool titleChanged, long elapsedMs)
    {
        if (screenChanged) _lastScreen = elapsedMs;
        if (networkBusy || titleChanged) _lastData = elapsedMs;
        if (screenChanged || networkBusy || titleChanged) _started = true;
        if (!_started) return elapsedMs >= _noStartMs;
        if (elapsedMs < _minMs) return false;

        bool screenQuiet = elapsedMs - _lastScreen >= QuietMs;
        bool dataQuiet = elapsedMs - _lastData >= QuietMs;
        if (screenQuiet && dataQuiet) return true;

        // Movement that goes on with nothing arriving is a video or an animation, not loading.
        if (!screenQuiet && elapsedMs - _lastData >= MotionOnlyMs) { StillMoving = true; return true; }

        // Many sites never hold still: banners rotate, adverts animate. After three seconds, quiet data
        // is enough. (The reverse is not: a still, blank screen with data arriving is a slow page.)
        if (elapsedMs >= EitherMs && dataQuiet) { StillMoving = true; return true; }
        return false;
    }
}
