namespace InstallChangeTracker.App.Ui;

/// <summary>
/// Runs work on its own single-threaded-apartment thread, off the UI thread. The Task Scheduler and
/// shortcut (WScript.Shell) COM objects behave best from an STA thread.
/// </summary>
internal static class Sta
{
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Install Change Tracker worker",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
