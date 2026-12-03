using System.Diagnostics.Tracing;
using System.IO;
using System.Text;

namespace Laveyana.LavPulse.Controls;

/// <summary>Opt-in playback transition events and a bounded Windows failure log.</summary>
public static class PlaybackUiDiagnostics
{
    internal const int MaximumLogBytes = 512 * 1024;
#if WINDOWS
    private static readonly object FailureGate = new();
    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LavPulse", "Diagnostics", "playback-ui.log");
#endif

    public static bool IsTracingEnabled => Events.Log.IsEnabled(EventLevel.Informational, EventKeywords.None);

    public static void Record(string area, string message)
    {
        System.Diagnostics.Debug.WriteLine($"LavPulse.{area}: {message}");
        if (IsTracingEnabled) Events.Log.Transition(area, message);
    }

    public static void RecordFailure(string area, string message)
    {
        System.Diagnostics.Debug.WriteLine($"LavPulse.{area}: {message}");
        if (Events.Log.IsEnabled(EventLevel.Error, EventKeywords.None)) Events.Log.Failure(area, message);
#if WINDOWS
        // A terminating process might never run a background writer.
        // Only failures use this synchronous path.
        try
        {
            lock (FailureGate) AppendFailure(LogPath, area, message);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("LavPulse diagnostic write failed: " + ex.Message); }
#endif
    }

    internal static void AppendFailure(string path, string area, string message)
    {
        if (area.Length > 64) area = area[..64];
        if (message.Length > 8192) message = message[..8192] + " [truncated]";
        string line = $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} thread={Environment.CurrentManagedThreadId} {area}: {message}{Environment.NewLine}";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path) && new FileInfo(path).Length > MaximumLogBytes - Encoding.UTF8.GetByteCount(line))
            File.Move(path, path + ".previous", overwrite: true);
        File.AppendAllText(path, line);
    }

    [EventSource(Name = "LavPulse-PlaybackUI")]
    private sealed class Events : EventSource
    {
        internal static readonly Events Log = new();

        [Event(1, Level = EventLevel.Informational)]
        public void Transition(string area, string message) => WriteEvent(1, area, message);

        [Event(2, Level = EventLevel.Error)]
        public void Failure(string area, string message) => WriteEvent(2, area, message);
    }
}
