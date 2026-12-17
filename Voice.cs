using System.Text.RegularExpressions;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;

namespace Wingsuit;

/// <summary>
/// Voice input: push-to-talk, tap-to-talk, or hands-free. Records the microphone into memory and transcribes it
/// with a local Whisper model. Audio never leaves this PC and is never written to disk.
/// </summary>
internal sealed class Voice : IDisposable
{
    // Speech model size. "Base" (~140 MB) is quick on a laptop CPU. "Small" (~470 MB) is noticeably
    // better with names and accents but roughly three times slower. Chosen in Settings.
    // "Tiny" (~75 MB) is the quickest and the least accurate. Chosen in Settings.
    private GgmlType EnglishModel => Accurate ? GgmlType.SmallEn : Fastest ? GgmlType.TinyEn : GgmlType.BaseEn;   // English-only: best for English
    private GgmlType MultilingualModel => Accurate ? GgmlType.Small : Fastest ? GgmlType.Tiny : GgmlType.Base;    // every other language, and auto-detect

    /// <summary>Use the smallest, quickest model. Ignored when Accurate is set.</summary>
    public bool Fastest { get; set; }

    /// <summary>Use the larger, slower, more accurate model.</summary>
    public bool Accurate { get; set; }

    /// <summary>Names and unusual words the owner uses, to steer spelling ("Priya, Zerodha, Tally").</summary>
    public string Words { get; set; } = "";

    private const int SampleRate = 16000;           // what Whisper expects
    private const double MinSeconds = 0.4;          // shorter than this is treated as an accidental tap
    private const double MaxSeconds = 30;           // Whisper handles 30 s per pass
    private const double SilenceLevel = 0.004;      // overall level below this is background hiss, not speech
    private const float SilencePeak = 0.02f;        // loudest sample below 2% of full scale counts as silence
    private const int TailMs = 250;                 // keep recording briefly so the last word isn't clipped

    // Nudges recognition toward the words that actually occur in PC commands.
    private const string EnglishHint =
        "Voice command for a Windows computer, spoken in Indian English. " +
        "Open Notepad, Chrome, Excel, Word, File Explorer, Settings. Write, type, search, click, save, close.";

    private static string ModelDir => Path.Combine(LocalStore.Dir, "models");

    private readonly Action<string> _log;
    private readonly object _lock = new();
    private WaveIn? _mic;
    private MemoryStream? _pcm;
    private SpeechGate? _gate;                      // set only while listening hands-free
    private const double PreRollSeconds = 0.6;      // audio kept from just before speech starts
    private long _speechEnd;                        // hands-free: where in the recording the last loud moment ended
    private WhisperFactory? _factory;
    private string? _factoryPath;

    public Voice(Action<string> log) => _log = log;

    public bool IsRecording => _mic is not null;

    /// <summary>True once a recording has filled the 30 seconds one command can hold.</summary>
    public bool ReachedLimit
    {
        get { lock (_lock) return _pcm is not null && _pcm.Length >= MaxSeconds * SampleRate * 2 - 4096; }
    }

    /// <summary>Hands-free: true once speech has begun.</summary>
    public bool HearingSpeech { get { lock (_lock) return _gate?.Speaking == true; } }

    /// <summary>Hands-free: true once the speaker has paused long enough to be finished.</summary>
    public bool HeardPause { get { lock (_lock) return _gate?.Finished == true; } }

    private static bool IsEnglish(string language) => language.Trim().Equals("en", StringComparison.OrdinalIgnoreCase);
    private GgmlType ModelFor(string language) => IsEnglish(language) ? EnglishModel : MultilingualModel;
    private static string PathFor(GgmlType model) => Path.Combine(ModelDir, $"ggml-{model.ToString().ToLowerInvariant()}.bin");

    /// <summary>Starts recording. Returns false (and logs why) if no microphone is usable.</summary>
    /// <param name="handsFree">Wait for speech and notice its end, instead of recording until told to stop.</param>
    public bool Start(string language, bool handsFree = false)
    {
        if (IsRecording) return true;
        try
        {
            _pcm = new MemoryStream();
            _gate = handsFree ? new SpeechGate() : null;
            _speechEnd = 0;
            _mic = new WaveIn { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 50 };
            _mic.DataAvailable += (_, e) =>
            {
                lock (_lock)
                {
                    if (_pcm is null || _pcm.Length >= MaxSeconds * SampleRate * 2) return;
                    _pcm.Write(e.Buffer, 0, e.BytesRecorded);
                    if (_gate is null) return;

                    int n = e.BytesRecorded / 2;
                    if (n == 0) return;
                    double energy = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double v = BitConverter.ToInt16(e.Buffer, i * 2) / 32768.0;
                        energy += v * v;
                    }
                    double level = Math.Sqrt(energy / n);
                    bool loud = level > _gate.Threshold;
                    _gate.Feed(level, (double)n / SampleRate);
                    if (loud && _gate.Speaking) _speechEnd = _pcm.Length;

                    // Until speech starts, keep only the last moment of audio, so silence never piles up.
                    int keep = (int)(PreRollSeconds * SampleRate) * 2;
                    if (!_gate.Speaking && !_gate.Finished && _pcm.Length > keep)
                    {
                        var tail = new MemoryStream();
                        tail.Write(_pcm.GetBuffer(), (int)_pcm.Length - keep, keep);
                        _pcm = tail;
                        _speechEnd = 0;
                    }
                }
            };
            _mic.StartRecording();
        }
        catch (Exception ex)
        {
            _mic?.Dispose();
            _mic = null;
            _pcm = null;
            _gate = null;
            _log($"Could not start the microphone: {ex.Message}");
            return false;
        }

        // Load the model while you are still speaking, so it is ready when you stop.
        string path = PathFor(ModelFor(language));
        if (File.Exists(path)) _ = Task.Run(() => { try { GetFactory(path); } catch { /* reported at transcription */ } });
        return true;
    }

    /// <summary>Stops recording and returns the spoken text, or null if nothing usable was heard.</summary>
    public async Task<string?> StopAndTranscribeAsync(string language, CancellationToken ct)
    {
        if (_mic is null) return null;
        language = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant();

        bool handsFree = _gate is not null;
        if (!handsFree) await Task.Delay(TailMs, ct);     // hands-free already waited through a pause
        float[] samples;
        try { _mic.StopRecording(); } catch { /* device vanished */ }
        _mic.Dispose();
        _mic = null;
        lock (_lock)
        {
            // Hands-free: drop the silent pause at the end, so there is less audio to transcribe.
            long length = _pcm!.Length;
            if (handsFree && _speechEnd > 0) length = Math.Min(length, _speechEnd + (long)(0.3 * SampleRate) * 2);
            samples = ToFloat(_pcm.GetBuffer(), (int)length);
            _pcm = null;
            _gate = null;
        }

        double seconds = (double)samples.Length / SampleRate;
        if (seconds < MinSeconds) return null;
        if (seconds >= MaxSeconds - 0.5) _log($"   (stopped listening at {MaxSeconds:0} seconds, the most one command can hold)");

        // Nothing but silence: the speech model would invent a phrase ("Thank you.") from it.
        float peak = 0;
        double energy = 0;
        foreach (float s in samples) { peak = Math.Max(peak, Math.Abs(s)); energy += s * s; }
        double loudness = Math.Sqrt(energy / samples.Length);       // overall level; a stray click barely moves it
        if (peak < SilencePeak || loudness < SilenceLevel)
        {
            _log("   (the microphone picked up no sound)");
            return null;
        }

        // Whisper behaves badly on clips under about a second, so pad with silence.
        if (samples.Length < SampleRate * 1.2) Array.Resize(ref samples, (int)(SampleRate * 1.2));

        var model = ModelFor(language);
        string path = PathFor(model);
        await EnsureModelAsync(model, path, ct);
        var started = DateTime.UtcNow;

        string text = await Task.Run(async () =>
        {
            var builder = GetFactory(path).CreateBuilder()
                .WithLanguage(language)
                .WithThreads(Threads)
                // Whisper normally analyses a full 30-second window however short the clip is.
                // Shrinking the window to the clip's length (50 frames per second, plus a margin)
                // is the biggest speed-up available for short commands.
                .WithAudioContextSize(AudioContextFor(seconds))
                .WithNoContext()
                .WithSingleSegment()
                // Hard stop for the "stuck record" failure, where a phrase is repeated endlessly:
                // nobody speaks more than about six tokens a second.
                .WithMaxTokensPerSegment(Math.Clamp((int)(seconds * 6) + 24, 32, 220));
            string words = Words.Trim();
            string hint = (IsEnglish(language) ? EnglishHint : "") +
                          (words.Length > 0 ? $" Names and words that may be said: {words}." : "");
            if (hint.Length > 0) builder = builder.WithPrompt(hint.Trim());

            await using var processor = builder.Build();
            var sb = new System.Text.StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, ct))
                sb.Append(segment.Text);
            return sb.ToString();
        }, ct);

        text = Clean(text);
        _log($"   (heard {seconds:0.0}s of speech, transcribed locally in {(DateTime.UtcNow - started).TotalSeconds:0.0}s" +
             $" with the {model} model on {Threads} threads)");
        return text.Length == 0 ? null : text;
    }

    private static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    internal static int AudioContextFor(double seconds) =>
        Math.Clamp((int)Math.Ceiling(seconds * 50) + 128, 512, 1500);   // never below about 10 s: tiny windows cause repetition

    /// <summary>Discards a recording in progress.</summary>
    public void Cancel()
    {
        try { _mic?.StopRecording(); } catch { }
        _mic?.Dispose();
        _mic = null;
        lock (_lock) _gate = null;
        lock (_lock) _pcm = null;
    }

    private WhisperFactory GetFactory(string path)
    {
        lock (_lock)
        {
            if (_factory is not null && _factoryPath == path) return _factory;
            _factory?.Dispose();
            _factory = WhisperFactory.FromPath(path);
            _factoryPath = path;
            return _factory;
        }
    }

    private async Task EnsureModelAsync(GgmlType model, string path, CancellationToken ct)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) return;

        Directory.CreateDirectory(ModelDir);
        _log($"Downloading the speech model \"{model}\" (one time, about {(Accurate ? 470 : Fastest ? 75 : 140)} MB)...");
        string tmp = path + ".part";
        try
        {
            await using (var src = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(model, cancellationToken: ct))
            await using (var dst = File.Create(tmp))
                await src.CopyToAsync(dst, ct);
            File.Move(tmp, path, overwrite: true);
            _log("Speech model ready.");
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static float[] ToFloat(byte[] pcm16, int byteCount)
    {
        var samples = new float[byteCount / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        return samples;
    }

    /// <summary>Removes Whisper's noise markers such as [BLANK_AUDIO] or (music).</summary>
    internal static string Clean(string text)
    {
        text = Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)", " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        text = Regex.Replace(text, @"^[\s,.;:!?\-]+", "");        // a stray comma or dash before the first word
        if (text.Length > 1 && text[0] == '"' && text[^1] == '"' && text.IndexOf('"', 1) == text.Length - 1)
            text = text[1..^1].Trim();                              // the whole command wrapped in quotation marks
        return Conversation.CollapseDoubled(Conversation.CollapseRepeats(text));
    }

    public void Dispose()
    {
        Cancel();
        lock (_lock) _factory?.Dispose();
    }
}
