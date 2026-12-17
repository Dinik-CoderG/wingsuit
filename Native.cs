using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Wingsuit;

// ---------------------------------------------------------------------------
// Win32 declarations
// ---------------------------------------------------------------------------
internal static class Win32
{
    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040;
    public const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    public const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_NOACTIVATE = 0x08000000L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern short VkKeyScanW(char ch);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int count);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottling info, uint size);

    /// <summary>
    /// Asks Windows not to slow this program down to save power. Windows 11 does that to programs
    /// whose window is not the one in front, which is always the case for Wingsuit while it works,
    /// and it makes speech recognition noticeably slower. Does nothing on older Windows.
    /// </summary>
    public static void RunAtFullSpeed()
    {
        try
        {
            var info = new PowerThrottling { Version = 1, ControlMask = 0x1 /* execution speed */, StateMask = 0 /* never throttle */ };
            SetProcessInformation(System.Diagnostics.Process.GetCurrentProcess().Handle, 4 /* ProcessPowerThrottling */,
                ref info, (uint)Marshal.SizeOf<PowerThrottling>());
        }
        catch { /* not available: carry on as before */ }
    }
    [DllImport("user32.dll")] public static extern bool FlashWindow(IntPtr hWnd, bool invert);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? className, string? title);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);
}

// ---------------------------------------------------------------------------
// Screen capture
// ---------------------------------------------------------------------------
/// <summary>A JPEG screenshot plus the factor that maps real pixels to image pixels.</summary>
internal sealed record Shot(string Base64Jpeg, double Scale, int Width, int Height);

internal static class ScreenGrab
{
    /// <summary>Longest side of the image sent to the model. Smaller = faster and cheaper.</summary>
    public static int MaxLongEdge = 1280;
    /// <summary>Used instead on very high-resolution screens (above 2000 pixels wide), where 1280 makes text unreadable.</summary>
    public static int MaxLongEdgeHighRes = 1600;
    public static long JpegQuality = 75;

    public static Shot Capture(Rectangle screen)
    {
        using var full = Grab(screen);
        int longEdge = Math.Max(screen.Width, screen.Height);
        double scale = Math.Min(1.0, (double)(longEdge > 2000 ? MaxLongEdgeHighRes : MaxLongEdge) / longEdge);
        return Encode(full, scale);
    }

    /// <summary>Returns a close-up of a region given in real screen pixels.</summary>
    public static Shot Zoom(Rectangle real, Rectangle screen)
    {
        real.Intersect(screen);
        if (real.Width < 4 || real.Height < 4) throw new ArgumentException("Zoom region is too small or off-screen.");
        using var crop = Grab(real);
        double scale = Math.Min(1.0, (double)MaxLongEdge / Math.Max(real.Width, real.Height));
        return Encode(crop, scale);
    }

    /// <summary>A tiny copy of the screen (64 x 36), for cheaply noticing whether anything is still changing.</summary>
    public static byte[] Fingerprint(Rectangle screen)
    {
        const int W = 64, H = 36;
        using var full = Grab(screen);
        using var small = new Bitmap(W, H, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;   // averages, so small changes still register
            g.DrawImage(full, new Rectangle(0, 0, W, H));
        }
        var data = small.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var bytes = new byte[W * H * 3];
            for (int y = 0; y < H; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * W * 3, W * 3);
            return bytes;
        }
        finally { small.UnlockBits(data); }
    }

    /// <summary>Average difference per colour value between two fingerprints, 0 (identical) to 255.</summary>
    public static double Difference(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 255;
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    private static Bitmap Grab(Rectangle r)
    {
        var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(r.Location, Point.Empty, r.Size);
        return bmp;
    }

    private static Shot Encode(Bitmap src, double scale)
    {
        int w = Math.Max(1, (int)Math.Round(src.Width * scale));
        int h = Math.Max(1, (int)Math.Round(src.Height * scale));
        using var dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
        using var ms = new MemoryStream();
        dst.Save(ms, codec, ep);
        return new Shot(Convert.ToBase64String(ms.ToArray()), scale, w, h);
    }
}

// ---------------------------------------------------------------------------
// Mouse and keyboard
// ---------------------------------------------------------------------------
internal static class InputSender
{
    private static readonly int InputSize = Marshal.SizeOf<Win32.INPUT>();

    private static readonly Dictionary<string, ushort> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["return"] = 0x0D, ["enter"] = 0x0D, ["kpenter"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["esc"] = 0x1B,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["space"] = 0x20,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["prior"] = 0x21, ["pagedown"] = 0x22, ["next"] = 0x22,
        ["ctrl"] = 0x11, ["control"] = 0x11, ["controll"] = 0x11, ["controlr"] = 0x11,
        ["alt"] = 0x12, ["altl"] = 0x12, ["altr"] = 0x12, ["shift"] = 0x10, ["shiftl"] = 0x10, ["shiftr"] = 0x10,
        ["super"] = 0x5B, ["superl"] = 0x5B, ["win"] = 0x5B, ["windows"] = 0x5B, ["cmd"] = 0x5B, ["meta"] = 0x5B,
        ["capslock"] = 0x14, ["print"] = 0x2C, ["printscreen"] = 0x2C, ["menu"] = 0x5D,
        ["plus"] = 0xBB, ["minus"] = 0xBD,
    };

    // Keys that need the "extended" flag so Windows doesn't treat them as numpad keys.
    private static readonly HashSet<ushort> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5D];

    public static Point CursorPos()
    {
        Win32.GetCursorPos(out var p);
        return new Point(p.X, p.Y);
    }

    public static void MoveTo(Point p) => Win32.SetCursorPos(p.X, p.Y);

    private static void Mouse(uint flags, int data = 0)
    {
        var inp = new Win32.INPUT { type = Win32.INPUT_MOUSE };
        inp.U.mi = new Win32.MOUSEINPUT { dwFlags = flags, mouseData = unchecked((uint)data) };
        Send([inp]);
    }

    public static void ButtonDown(string button = "left") => Mouse(button switch
    {
        "right" => Win32.MOUSEEVENTF_RIGHTDOWN, "middle" => Win32.MOUSEEVENTF_MIDDLEDOWN, _ => Win32.MOUSEEVENTF_LEFTDOWN
    });

    public static void ButtonUp(string button = "left") => Mouse(button switch
    {
        "right" => Win32.MOUSEEVENTF_RIGHTUP, "middle" => Win32.MOUSEEVENTF_MIDDLEUP, _ => Win32.MOUSEEVENTF_LEFTUP
    });

    public static async Task ClickAsync(string button, int count)
    {
        for (int i = 0; i < count; i++)
        {
            ButtonDown(button);
            await Task.Delay(25);
            ButtonUp(button);
            if (i < count - 1) await Task.Delay(70);
        }
    }

    public static async Task DragAsync(Point from, Point to)
    {
        MoveTo(from);
        await Task.Delay(80);
        ButtonDown();
        const int steps = 12;
        for (int i = 1; i <= steps; i++)
        {
            MoveTo(new Point(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
            await Task.Delay(15);
        }
        await Task.Delay(60);
        ButtonUp();
    }

    public static void Scroll(string direction, int clicks)
    {
        int delta = 120 * Math.Clamp(clicks, 1, 50);
        switch (direction)
        {
            case "up": Mouse(Win32.MOUSEEVENTF_WHEEL, delta); break;
            case "down": Mouse(Win32.MOUSEEVENTF_WHEEL, -delta); break;
            case "right": Mouse(Win32.MOUSEEVENTF_HWHEEL, delta); break;
            case "left": Mouse(Win32.MOUSEEVENTF_HWHEEL, -delta); break;
            default: throw new ArgumentException($"Unknown scroll direction '{direction}'.");
        }
    }

    /// <summary>Text this long or longer is pasted in one step; shorter text is typed key by key.</summary>
    public const int PasteThreshold = 4;

    /// <summary>
    /// Enters text into the focused app. Pasting is used for anything but very short text,
    /// because some apps (notably the Windows 11 Notepad) drop or reorder fast keystrokes.
    /// </summary>
    public static async Task TypeTextAsync(string text, CancellationToken ct, bool keyByKey = false)
    {
        if (!keyByKey && text.Length >= PasteThreshold && await TryPasteAsync(text, ct)) return;
        await TypeKeysAsync(text, ct);
    }

    // The owner's clipboard is put back a moment after a paste, in the background, so typing does not
    // hold up the next step. If more text is typed before that happens, the original is carried over.
    private static CancellationTokenSource? _restore;
    private static string? _ownersClipboard;

    private static async Task<bool> TryPasteAsync(string text, CancellationToken ct)
    {
        string? saved = null;
        if (_restore is not null)
        {
            _restore.Cancel();              // the clipboard still holds our previous text, not the owner's
            _restore = null;
            saved = _ownersClipboard;
        }
        else
        {
            try { if (Clipboard.ContainsText()) saved = Clipboard.GetText(); } catch (ExternalException) { }
        }

        try
        {
            var data = new DataObject();
            string pasted = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            data.SetData(DataFormats.UnicodeText, pasted);
            // Ask Windows not to keep this in clipboard history (Win+V) or sync it to the cloud.
            foreach (var flag in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                data.SetData(flag, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, false, 5, 100);
        }
        catch (ExternalException) { return false; }   // clipboard busy: fall back to key-by-key typing

        await Task.Delay(60, ct);
        await PressComboAsync("ctrl+v", 1, ct);
        await Task.Delay(300, ct);                  // let the app take the text before the next key arrives

        string pastedText = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        _ownersClipboard = saved;
        var restore = _restore = new CancellationTokenSource();
        _ = RestoreClipboardLaterAsync(pastedText, saved, restore);
        return true;
    }

    /// <summary>
    /// Gives a slow app time to read the clipboard, then puts back what the owner had there,
    /// unless they copied something new meanwhile.
    /// </summary>
    private static async Task RestoreClipboardLaterAsync(string ours, string? saved, CancellationTokenSource cts)
    {
        try { await Task.Delay(700, cts.Token); }
        catch (OperationCanceledException) { return; }
        if (ReferenceEquals(_restore, cts)) { _restore = null; _ownersClipboard = null; }
        try
        {
            bool stillOurs = Clipboard.ContainsText() && Clipboard.GetText() == ours;
            if (stillOurs) { if (saved is not null) Clipboard.SetText(saved); else Clipboard.Clear(); }
        }
        catch (ExternalException) { }
    }

    /// <summary>Types any Unicode text key by key, independent of the keyboard layout.</summary>
    private static async Task TypeKeysAsync(string text, CancellationToken ct)
    {
        int n = 0;
        foreach (char ch in text.Replace("\r\n", "\n"))
        {
            ct.ThrowIfCancellationRequested();
            if (ch == '\n') Tap(0x0D);
            else if (ch == '\t') Tap(0x09);
            else
            {
                var down = new Win32.INPUT { type = Win32.INPUT_KEYBOARD };
                down.U.ki = new Win32.KEYBDINPUT { wScan = ch, dwFlags = Win32.KEYEVENTF_UNICODE };
                var up = down;
                up.U.ki.dwFlags |= Win32.KEYEVENTF_KEYUP;
                Send([down, up]);
            }
            // Pace the input: the Windows 11 Notepad and some other apps drop or reorder very fast keystrokes.
            await Task.Delay(++n % 10 == 0 ? 25 : 6, ct);
        }
    }

    /// <summary>Waits (up to 3 s) until Ctrl, Alt, Shift and Win are physically released.</summary>
    public static async Task WaitForModifiersReleasedAsync(CancellationToken ct)
    {
        int[] mods = [0x10, 0x11, 0x12, 0x5B, 0x5C];
        bool wasHeld = false;
        for (int i = 0; i < 150 && mods.Any(vk => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0); i++)
        {
            wasHeld = true;
            await Task.Delay(20, ct);
        }
        if (wasHeld) await Task.Delay(120, ct);
    }

    private readonly record struct KeyStroke(ushort Vk, bool Shift);

    private static KeyStroke Resolve(string name)
    {
        string k = name.Trim();
        string norm = k.Replace("_", "").Replace("-", "");
        if (norm.Length > 0 && Keys.TryGetValue(norm, out var vk)) return new(vk, false);
        if (norm.Length is 2 or 3 && (norm[0] is 'f' or 'F') && int.TryParse(norm[1..], out int f) && f is >= 1 and <= 24)
            return new((ushort)(0x70 + f - 1), false);
        if (k.Length == 1)
        {
            short s = Win32.VkKeyScanW(k[0]);
            if (s != -1) return new((ushort)(s & 0xFF), (s & 0x100) != 0);
        }
        throw new ArgumentException($"Unknown key '{name}'.");
    }

    private static List<KeyStroke> ParseCombo(string combo)
    {
        if (combo == "+") return [Resolve("plus")];
        var list = new List<KeyStroke>();
        foreach (var part in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(Resolve(part));
        if (list.Count == 0) throw new ArgumentException("Empty key combination.");
        return list;
    }

    private static void Key(ushort vk, bool up)
    {
        var inp = new Win32.INPUT { type = Win32.INPUT_KEYBOARD };
        uint flags = (up ? Win32.KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? Win32.KEYEVENTF_EXTENDEDKEY : 0);
        inp.U.ki = new Win32.KEYBDINPUT { wVk = vk, dwFlags = flags };
        Send([inp]);
    }

    private static void Tap(ushort vk) { Key(vk, false); Key(vk, true); }

    /// <summary>Presses the keys of a combination like "ctrl+s" (no release).</summary>
    public static void ComboDown(string combo)
    {
        var keys = ParseCombo(combo);
        if (keys.Any(k => k.Shift) && keys.All(k => k.Vk != 0x10)) Key(0x10, false);
        foreach (var k in keys) Key(k.Vk, false);
    }

    public static void ComboUp(string combo)
    {
        var keys = ParseCombo(combo);
        for (int i = keys.Count - 1; i >= 0; i--) Key(keys[i].Vk, true);
        if (keys.Any(k => k.Shift) && keys.All(k => k.Vk != 0x10)) Key(0x10, true);
    }

    public static async Task PressComboAsync(string combo, int repeat, CancellationToken ct)
    {
        for (int i = 0; i < Math.Clamp(repeat, 1, 100); i++)
        {
            ct.ThrowIfCancellationRequested();
            ComboDown(combo);
            await Task.Delay(30);
            ComboUp(combo);
            await Task.Delay(40);
        }
    }

    private static void Send(Win32.INPUT[] inputs)
    {
        if (Win32.SendInput((uint)inputs.Length, inputs, InputSize) == 0)
            throw new InvalidOperationException(
                "Windows refused the input. This happens when the target app runs as administrator and Wingsuit does not.");
    }
}

// ---------------------------------------------------------------------------
// Safety helpers and local storage
// ---------------------------------------------------------------------------
internal static class Safety
{
    public static readonly string[] DefaultBlocked =
    [
        "bank", "netbanking", "net banking", "password", "1password", "bitwarden", "keepass", "lastpass",
        "authenticator", "credential", "paypal", "paytm", "phonepe", "google pay", "wallet",
        "metatrader", "tradingview", "zerodha", "groww", "upstox", "binance", "coinbase", "demat",
    ];

    public static string WindowTitle(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        Win32.GetWindowTextW(hWnd, sb, sb.Capacity);
        string title = sb.ToString().Trim();
        if (title.Length == 0) title = ProcessNameOf(hWnd);
        return title.Length > 70 ? title[..70] + "..." : title;
    }

    private static string ProcessNameOf(IntPtr hWnd)
    {
        try
        {
            Win32.GetWindowThreadProcessId(hWnd, out uint pid);
            return pid == 0 ? "" : System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
        }
        catch { return ""; }
    }

    /// <summary>
    /// True only if the window in front is the Windows Run dialog: a standard dialog owned by
    /// Explorer, holding the text drop-down that confirmation boxes lack, and not the window
    /// that was already in front before Win+R was pressed.
    /// </summary>
    public static bool ForegroundIsRunDialog(IntPtr inFrontBefore)
    {
        var fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == inFrontBefore) return false;
        var sb = new StringBuilder(64);
        if (Win32.GetClassNameW(fg, sb, sb.Capacity) == 0 || sb.ToString() != "#32770") return false;
        if (Win32.FindWindowExW(fg, IntPtr.Zero, "ComboBox", null) == IntPtr.Zero) return false;
        return ProcessNameOf(fg).Equals("explorer", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// If the window in front belongs to a program running as administrator while Wingsuit is not,
    /// Windows silently drops our mouse and keyboard input. Returns that program's name, else null.
    /// </summary>
    public static string? ForegroundBlocksInput()
    {
        try
        {
            if (IsElevated(Environment.ProcessId) == true) return null;     // we are admin too: nothing is blocked
            var fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || IsElevated((int)pid) != true) return null;
            string name = ProcessNameOf(fg);
            return name.Length > 0 ? name : "an administrator program";
        }
        catch { return null; }
    }

    /// <summary>True/false if known; a process we are not even allowed to query is treated as elevated.</summary>
    private static bool? IsElevated(int pid)
    {
        IntPtr process = Win32.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, (uint)pid);
        if (process == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5 ? true : null;
        try
        {
            if (!Win32.OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out IntPtr token))
                return Marshal.GetLastWin32Error() == 5 ? true : null;
            try
            {
                return Win32.GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _)
                    ? elevated != 0 : null;
            }
            finally { Win32.CloseHandle(token); }
        }
        finally { Win32.CloseHandle(process); }
    }

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "WindowsTerminal", "wt", "conhost", "OpenConsole", "bash", "wsl", "mintty", "alacritty",
    };

    /// <summary>The name of the command-line program in front, or null if the window in front is not one.</summary>
    public static string? ForegroundTerminalName()
    {
        string name = ProcessNameOf(Win32.GetForegroundWindow());
        return Terminals.Contains(name) ? name : null;
    }

    /// <summary>
    /// The accessible name of the control at a screen point ("Send", "Delete"), read through
    /// Windows UI Automation. Returns "" if the app does not expose one or does not answer quickly.
    /// </summary>
    public static string ElementNameAt(Point p)
    {
        try
        {
            var lookup = Task.Run(() =>
            {
                var element = System.Windows.Automation.AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
                return element?.Current.Name ?? "";
            });
            return lookup.Wait(1000) ? lookup.Result.Trim() : "";
        }
        catch { return ""; }
    }

    /// <summary>Returns the title of a visible, non-minimised window whose title contains a blocked keyword.</summary>
    public static string? FindBlockedWindow(IReadOnlyList<string> keywords, IntPtr self)
    {
        string? hit = null;
        Win32.EnumWindows((h, _) =>
        {
            if (h == self || !Win32.IsWindowVisible(h) || Win32.IsIconic(h)) return true;
            var sb = new StringBuilder(512);
            if (Win32.GetWindowTextW(h, sb, sb.Capacity) == 0) return true;
            string title = sb.ToString();
            foreach (var k in keywords)
            {
                if (title.Contains(k, StringComparison.OrdinalIgnoreCase)) { hit = title; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return hit;
    }
}

/// <summary>
/// Facts about this PC that differ from machine to machine and help the model aim: Windows version,
/// monitors, display scale, where the taskbar icons sit. Read afresh for every conversation, because
/// monitors get plugged in and settings change. Screenshot size itself is measured on every capture.
/// </summary>
internal static class Machine
{
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    private static int ScalePercent(Screen screen)
    {
        try
        {
            var centre = new Point(screen.Bounds.Left + screen.Bounds.Width / 2, screen.Bounds.Top + screen.Bounds.Height / 2);
            var monitor = MonitorFromPoint(centre, 2 /* nearest */);
            if (GetDpiForMonitor(monitor, 0 /* effective */, out uint dpi, out _) == 0 && dpi > 0)
                return (int)Math.Round(dpi * 100.0 / 96);
        }
        catch { /* older Windows: report no scale */ }
        return 0;
    }

    private static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>True when the Start button and app icons sit in the middle of the taskbar (the Windows 11 default).</summary>
    private static bool TaskbarCentred()
    {
        if (!IsWindows11) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("TaskbarAl") is not int al || al != 0;
        }
        catch { return true; }
    }

    /// <summary>One line for the activity log, for example "Windows 11, 1920 x 1080 at 125%, taskbar icons centred".</summary>
    public static string Summary()
    {
        try
        {
            var screens = Screen.AllScreens;
            var parts = screens.Select(s =>
            {
                int scale = ScalePercent(s);
                return $"{s.Bounds.Width} x {s.Bounds.Height}" + (scale > 0 ? $" at {scale}%" : "") + (s.Primary && screens.Length > 1 ? " (main)" : "");
            });
            string os = (IsWindows11 ? "Windows 11" : "Windows 10") + $" build {Environment.OSVersion.Version.Build}";
            string monitors = screens.Length == 1 ? "" : $"{screens.Length} monitors: ";
            return $"{os}, {monitors}{string.Join(", ", parts)}, taskbar icons {(TaskbarCentred() ? "centred" : "at the left")}, " +
                   $"display language {System.Globalization.CultureInfo.CurrentUICulture.Name}";
        }
        catch (Exception ex) { return "could not be read (" + ex.Message + ")"; }
    }

    /// <summary>The same facts, worded for the model.</summary>
    public static string PromptLines()
    {
        bool centred = TaskbarCentred();
        return $"- About this PC: {Summary()}.\n" +
               "  Each screenshot shows the one monitor that holds the active window, scaled down to fit.\n" +
               (centred
                   ? "  The taskbar icons are centred: the Start button is the first icon of the centred group, near the middle of the taskbar, NOT in the bottom-left corner."
                   : "  The taskbar icons start at the left: the Start button is in the bottom-left corner.");
    }
}

/// <summary>How much data this PC has received, for noticing that a page is still loading.</summary>
internal static class Net
{
    private static System.Net.NetworkInformation.NetworkInterface[]? _cards;
    private static DateTime _listedAt;

    /// <summary>Total bytes received on all active network connections, or -1 if that cannot be read.</summary>
    public static long BytesReceived()
    {
        try
        {
            // Listing the connections is the slow part, so the list is reused for a few seconds.
            if (_cards is null || (DateTime.UtcNow - _listedAt).TotalSeconds > 5)
            {
                _cards = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                                n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    .ToArray();
                _listedAt = DateTime.UtcNow;
            }
            long total = 0;
            foreach (var card in _cards) total += card.GetIPStatistics().BytesReceived;
            return total;
        }
        catch { _cards = null; return -1; }
    }
}

internal static class LocalStore
{
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wingsuit");
    // Claude keeps the original file name so an already-saved key still works.
    private static string KeyFile(string provider) =>
        Path.Combine(Dir, provider == "claude" ? "apikey.dat" : $"apikey-{provider}.dat");
    private static string SettingsFile => Path.Combine(Dir, "settings.json");
    private static string BlockFile => Path.Combine(Dir, "blocked.txt");
    public static string LogDir => Path.Combine(Dir, "logs");

    static LocalStore()
    {
        // The app was called LocalPilot before its first release; carry that folder over once.
        try
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalPilot");
            if (!Directory.Exists(Dir) && Directory.Exists(old)) Directory.Move(old, Dir);
        }
        catch { /* start with a fresh folder instead */ }
        Directory.CreateDirectory(LogDir);
    }

    /// <summary>Stores the key encrypted with Windows DPAPI; only this Windows user can decrypt it.</summary>
    public static void SaveApiKey(string provider, string key) =>
        File.WriteAllBytes(KeyFile(provider), ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));

    public static string? LoadApiKey(string provider)
    {
        try
        {
            string file = KeyFile(provider);
            if (!File.Exists(file)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }

    public static void DeleteApiKey(string provider)
    {
        try { File.Delete(KeyFile(provider)); } catch { }
    }

    /// <summary>Non-secret choices (provider, model per provider, custom server address).</summary>
    public static System.Text.Json.Nodes.JsonObject LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsFile))
                    is System.Text.Json.Nodes.JsonObject o) return o;
        }
        catch { /* a damaged settings file just means defaults */ }
        return [];
    }

    public static void SaveSettings(System.Text.Json.Nodes.JsonObject settings)
    {
        try { File.WriteAllText(SettingsFile, settings.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    /// <summary>One keyword per line; edit blocked.txt to change the list.</summary>
    public static List<string> LoadBlockedKeywords()
    {
        if (!File.Exists(BlockFile))
            File.WriteAllLines(BlockFile, Safety.DefaultBlocked);
        return File.ReadAllLines(BlockFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
    }

    public static void AppendLog(string jsonLine)
    {
        try { File.AppendAllText(Path.Combine(LogDir, $"{DateTime.Now:yyyy-MM-dd}.jsonl"), jsonLine + Environment.NewLine); }
        catch { /* logging must never break a task */ }
    }
}
