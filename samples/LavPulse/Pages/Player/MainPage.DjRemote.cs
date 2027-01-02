#if WINDOWS
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Remote;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private Task? _djRemote;

    // Only the Windows DJ workspace exposes this current-user local pipe.
    // LavOSC remains the sole owner of the LAN-facing UDP receiver.
    private async Task RunDjRemoteAsync(DjPlaybackSession session, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(DjRemoteWire.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(2));
                        var request = await DjRemoteWire.ReadAsync<DjRemoteRequest>(pipe, timeout.Token).ConfigureAwait(false);
                        var response = await DispatchDjRemoteAsync(session, request, timeout.Token).ConfigureAwait(false);
                        await DjRemoteWire.WriteAsync(pipe, response, timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when (error is IOException or System.Text.Json.JsonException or OperationCanceledException ||
                    error is InvalidDataException)
                {
                    // A client disconnect or malformed request must not affect audio.
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            RecordDiagnosticFailure("dj.remote.pipe", error);
        }
    }

    private Task<DjRemoteResponse> DispatchDjRemoteAsync(DjPlaybackSession session, DjRemoteRequest request,
        CancellationToken token)
    {
        var result = new TaskCompletionSource<DjRemoteResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Dispatcher.Dispatch(() =>
        {
            if (token.IsCancellationRequested || _closed || _djSwitching ||
                !ReferenceEquals(_djSession, session) || _djView is not { } view)
            {
                result.TrySetResult(new(false));
                return;
            }

            try
            {
                if (request.Address == DjRemoteWire.Snapshot)
                    result.TrySetResult(new(true, CaptureDjRemoteState(session, view)));
                else
                    result.TrySetResult(new(ApplyDjRemoteCommand(session, view, request)));
            }
            catch (Exception error)
            {
                RecordDiagnosticFailure("dj.remote.command", error);
                result.TrySetResult(new(false));
            }
        }))
            result.TrySetResult(new(false));
        return result.Task.WaitAsync(token);
    }

    private bool ApplyDjRemoteCommand(DjPlaybackSession session,
        Laveyana.LavPulse.Controls.DjWorkspaceView view, DjRemoteRequest request)
    {
        if (!DjRemoteWire.TryNormalize(request.Address, request.Value, out double value, out _))
            return false;
        double age = Stopwatch.GetElapsedTime(request.ReceivedTimestamp).TotalMilliseconds;
        bool tap = request.Address.EndsWith("/tap", StringComparison.Ordinal);
        if (age < 0 || age > (tap ? 250 : 750)) return false;
        string path = request.Address[DjRemoteWire.Prefix.Length..];
        if (path == "queue/prev") { view.StepQueue(-1); return true; }
        if (path == "queue/next") { view.StepQueue(1); return true; }

        var deck = (DjDeck)(path[5] - 'a');
        string action = path[7..];
        var state = session.Snapshot[deck];
        if (view.SelectedDeck != deck) view.SelectDeck(deck);
        if (action == "select") return true;
        if (action == "load")
        {
            if (view.SelectedTrack is not { } file || state.IsPlaying) return false;
            view.Assign(deck, file);
            return true;
        }
        if (action == "volume")
        {
            SetDjVolume(deck, (float)value);
            return true;
        }
        if (state.Track is not { } track || _djLoads[(int)deck] is not null) return false;

        switch (action)
        {
            case "play/toggle": ToggleDjDeck(deck); break;
            case "sync": SyncDjDeck(deck); break;
            case "beat/prev": ShiftDjCue(deck, state, -1, false); break;
            case "beat/next": ShiftDjCue(deck, state, 1, false); break;
            case "phase/prev": ShiftDjCue(deck, state, -1, true); break;
            case "phase/next": ShiftDjCue(deck, state, 1, true); break;
            case "bpm/down": StepDjRate(deck, state, -1); break;
            case "bpm/up": StepDjRate(deck, state, 1); break;
            case "rate": SetDjRate(deck, value); break;
            case "seek":
                SeekDjDeck(deck, (long)Math.Round(value * Math.Max(0, track.Waveform.TotalFrames - 1)));
                break;
            case "tap":
                if (!state.IsPlaying) return false;
                // Do not claim a calibrated phone-to-PC delay. Keep the existing
                // tap pipeline and separately report the observed local IPC delay.
                _diagnostics.Record(Diagnostics.DiagnosticCategory.Audio, "dj.remote.tap", deck: deck.ToString(),
                    metrics: new() { ["localDelayMs"] = age });
                RecordDjTap(deck);
                break;
            default: return false;
        }
        return true;
    }

    private DjRemoteState CaptureDjRemoteState(DjPlaybackSession session,
        Laveyana.LavPulse.Controls.DjWorkspaceView view)
    {
        var current = session.Snapshot;
        var audible = session.PresentedSnapshot;
        var decks = new DjRemoteDeck[4];
        for (int n = 0; n < decks.Length; n++)
        {
            var deck = (DjDeck)n;
            var state = current[deck];
            var presented = audible[deck];
            long position = state.IsPlaying && ReferenceEquals(state.Track, presented.Track) && presented.Track is not null
                ? presented.Position : state.Position;
            var track = state.Track;
            double bpm = track?.EffectiveRhythm?.BpmAt(position) ?? 0;
            string bpmText = double.IsFinite(bpm) && bpm > 0
                ? (bpm * state.Rate).ToString("0.0", CultureInfo.InvariantCulture) + " BPM" : "-- BPM";
            double seek = track is not null
                ? Math.Clamp(position / (double)Math.Max(1, track.Waveform.TotalFrames - 1), 0, 1) : 0;
            string title = _djPending[n] is { } pending ? "LOADING: " + DjRemoteTitle(pending)
                : track?.Title ?? "NO TRACK";
            decks[n] = new(CleanDjRemoteText(title), bpmText, view.SelectedDeck == deck,
                state.IsPlaying, state.Volume, state.Rate, seek);
        }
        string selection = view.SelectedTrack is { } file ? "QUEUE | " + DjRemoteTitle(file) : "QUEUE | NO SELECTION";
        return new(CleanDjRemoteText(selection), decks);
    }

    private string DjRemoteTitle(TrackFile file) => _library.GetDisplayMetadata(file)?.Title ??
        _library.GetPrepared(file)?.Title ?? _library.GetMetadata(file)?.Title ?? Path.GetFileNameWithoutExtension(file.Name);

    private static string CleanDjRemoteText(string value)
    {
        value = value.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ');
        // Do not send unbounded metadata, paths, or PCM to the control surface.
        return value.Length > 240 ? value[..240] : value;
    }
}
#endif
