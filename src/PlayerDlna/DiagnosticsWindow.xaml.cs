using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PlayerDlna;

public partial class DiagnosticsWindow : Window
{
    // DWMWA_USE_IMMERSIVE_DARK_MODE (attribute 20); older Windows builds keep the light title bar.
    private const int DwmwaUseImmersiveDarkMode = 20;

    public DiagnosticsWindow()
    {
        InitializeComponent();

        // Avoid the white flash: the window stays fully transparent until its first frame has
        // actually been rendered, then appears.
        Opacity = 0;
        ContentRendered += (_, _) => Opacity = 1;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Dark title bar to match the dark card, as in the settings window.
        int darkMode = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
