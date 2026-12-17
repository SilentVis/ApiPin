using Velopack;

namespace ApiPin.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Must run first: the installer and updater start the app with special arguments (install, update,
        // uninstall hooks), which Velopack handles here and then exits. A normal start just continues.
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
