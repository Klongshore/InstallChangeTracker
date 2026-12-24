using InstallChangeTracker.App.Ui;

namespace InstallChangeTracker.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "Install Change Tracker", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Run(new MainForm(AppServices.Create()));
    }
}
