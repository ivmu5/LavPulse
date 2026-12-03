using System.Diagnostics.Tracing;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static void CheckPlaybackUiDiagnostics(string directory)
    {
        _ = PlaybackUiDiagnostics.IsTracingEnabled;
        var provider = EventSource.GetSources().Single(source => source.Name == "LavPulse-PlaybackUI");
        using (var listener = new PlaybackTraceListener())
        {
            listener.EnableEvents(provider, EventLevel.Error);
            PlaybackUiDiagnostics.Record("Waveform", "disabled transition");
            Require(listener.Records.Count == 0, "A failure-only trace got ordinary milestones.");
            listener.EnableEvents(provider, EventLevel.Informational);
            Require(PlaybackUiDiagnostics.IsTracingEnabled, "The opt-in event source was not enabled.");
            PlaybackUiDiagnostics.Record("Waveform", "first draw");
            Require(listener.Records.SequenceEqual(new[] { ("Waveform", "first draw") }),
                "The playback trace lost its milestone fields.");
        }

        string path = Path.Combine(directory, "ui-diagnostics", "playback-ui.log");
        string longMessage = new('\u0416', 10000);
        for (int i = 0; i < 80; i++) PlaybackUiDiagnostics.AppendFailure(path, "WinUI", longMessage);
        PlaybackUiDiagnostics.AppendFailure(path, "Deck", "last failure");
        Require(new FileInfo(path).Length <= PlaybackUiDiagnostics.MaximumLogBytes &&
            new FileInfo(path + ".previous").Length <= PlaybackUiDiagnostics.MaximumLogBytes,
            "UTF-8 failure rotation exceeded its byte limit.");
        string log = File.ReadAllText(path);
        Require(log.Contains("[truncated]") && log.Contains("Deck: last failure"),
            "A large exception displaced the latest failure or was not bounded.");
        Console.WriteLine("OK: opt-in playback UI tracing and bounded UTF-8 failure persistence.");
    }

    private sealed class PlaybackTraceListener : EventListener
    {
        public List<(string, string)> Records { get; } = [];

        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (args.EventId == 1 && args.Payload is [string area, string message]) Records.Add((area, message));
        }
    }
}
