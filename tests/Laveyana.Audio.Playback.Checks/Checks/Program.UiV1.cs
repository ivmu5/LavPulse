#if LAVPULSE_V1_UI
using Laveyana.LavPulse;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;

internal static partial class Program
{
    private static async Task CheckPreviewWorkAsync()
    {
        using var resources = new UiResourceCoordinator(new(new(1, 1, 1)));
        await using var scheduler = new UiJobScheduler(resources, capacity: 4);
        await using var preview = new PreviewBackgroundWork(scheduler);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analysis = preview.RunAsync(PlayerBackgroundOperation.Analysis, async token =>
        {
            started.TrySetResult();
            await finish.Task.WaitAsync(token);
            return 7;
        }, CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cancel = new CancellationTokenSource();
            var archive = preview.RunAsync<int>(PlayerBackgroundOperation.Archive,
                _ => throw new InvalidOperationException("The queued archive must not run."), cancel.Token);
            var import = preview.RunAsync(PlayerBackgroundOperation.Import, _ => Task.FromResult(11), CancellationToken.None);
            Require(scheduler.GetUsage().Waiting == 2, "Preview work started without a shared read permit.");
            await cancel.CancelAsync();
            try
            {
                await archive.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Queued archive cancellation did not reach the caller.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            finish.TrySetResult();
            Require(await analysis.WaitAsync(TimeSpan.FromSeconds(5)) == 7 &&
                await import.WaitAsync(TimeSpan.FromSeconds(5)) == 11, "Preview background results changed.");
        }
        finally { finish.TrySetResult(); }

        var error = new IOException("Import error");
        try
        {
            await preview.RunAsync<int>(PlayerBackgroundOperation.Import, _ => Task.FromException<int>(error), CancellationToken.None);
            throw new InvalidOperationException("The original import error was lost.");
        }
        catch (IOException failure) when (ReferenceEquals(error, failure)) { }
        Console.WriteLine("OK: V1 shared job permits, queued cancellation and original failures.");
    }
}
#endif
