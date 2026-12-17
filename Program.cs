namespace Wingsuit;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Per-monitor DPI awareness (set in the .csproj) makes screenshots and
        // mouse coordinates use the same physical pixels.
        // Two copies would both hear the voice key and run the same command twice.
        using var single = new Mutex(true, "Wingsuit.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("Wingsuit is already running. Look for its window or its taskbar button.", "Wingsuit",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Win32.RunAtFullSpeed();
        ApplicationConfiguration.Initialize();
        // Dark title bar, scroll bars and drop-downs to match the panel's own colours.
#pragma warning disable WFO5001   // dark mode is still marked experimental in WinForms
        Application.SetColorMode(SystemColorMode.Dark);
#pragma warning restore WFO5001
        Application.Run(new MainForm());
    }
}
