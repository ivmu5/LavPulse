#if LAVPULSE_V1_UI
using System.Runtime.ExceptionServices;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;

namespace Laveyana.LavPulse;

internal enum PlayerBackgroundOperation { Analysis, Import, Archive }

internal sealed class PreviewBackgroundWork : IAsyncDisposable
{
    private static readonly UiKey<UiResourceGroup> GroupKey = new("lavpulse.background");
    private readonly UiJobGroup _group;

    internal PreviewBackgroundWork(UiJobScheduler scheduler) => _group = scheduler.CreateGroup(GroupKey);

    internal async Task<T> RunAsync<T>(PlayerBackgroundOperation operation, Func<CancellationToken, Task<T>> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ExceptionDispatchInfo? failure = null;
        var job = _group.Submit<T>(Options(operation), async context =>
        {
            try { return await work(context.Stopping).ConfigureAwait(false); }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
                throw;
            }
        });
        using var cancellation = token.UnsafeRegister(static handle => _ = CancelAsync((UiJobHandle)handle!), job);
        var result = await job.WaitAsync().ConfigureAwait(false);
        if (result.TryGetValue(out var value)) return value;
        if (result.Status == UiResultStatus.Cancelled)
            throw new OperationCanceledException(token.IsCancellationRequested ? token : new CancellationToken(canceled: true));
        failure?.Throw();
        throw new InvalidOperationException(result.Error?.Message ?? "Background work failed.");
    }

    private static UiJobOptions Options(PlayerBackgroundOperation operation) => operation switch
    {
        PlayerBackgroundOperation.Analysis => new(new(GroupKey, 1, 1, 1, Reads: 1)),
        PlayerBackgroundOperation.Import => new(new(GroupKey, Reads: 1, Writes: 1, Priority: UiResourcePriority.AboveNormal), UiJobExecution.Io),
        PlayerBackgroundOperation.Archive => new(new(GroupKey, 1, 1, 1, Reads: 1, Writes: 1, Priority: UiResourcePriority.Low)),
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    private static async Task CancelAsync(UiJobHandle job)
    {
        try { await job.CancelAsync().ConfigureAwait(false); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    public ValueTask DisposeAsync() => _group.DisposeAsync();
}
#endif
