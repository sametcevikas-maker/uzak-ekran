namespace UzakEkran.Agent.Desktop.Tests;

/// <summary>Runs a test on a thread that may have windows.</summary>
internal static class Ui
{
    public static Task Run(Func<Task> test) => RunHere(test).WaitAsync(TimeSpan.FromMinutes(2));

    private static Task RunHere(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using var loop = new ApplicationContext();
            // Otherwise an error in a window's event opens a dialog that waits for somebody to close it.
            Application.ThreadException += (_, e) => done.TrySetException(e.Exception);
            async void Go()
            {
                try
                {
                    await test();
                    done.TrySetResult();
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }
                loop.ExitThread();
            }
            Go();
            if (!done.Task.IsCompleted) Application.Run(loop);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    /// <summary>Waits, with the window going on, until something is true.</summary>
    public static async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !condition(); await Task.Delay(20))
            if (DateTime.UtcNow > end) throw new TimeoutException($"Not within {seconds} s: {what}");
    }

    public static Button Button(Control within, string text) =>
        All(within).OfType<Button>().Single(b => b.Text == text);

    public static bool Says(Control within, string text) =>
        All(within).OfType<Label>().Any(l => l.Visible && l.Text.Contains(text));

    private static IEnumerable<Control> All(Control within) =>
        within.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));
}
