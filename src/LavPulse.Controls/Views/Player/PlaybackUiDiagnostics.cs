using System.IO;

namespace Laveyana.LavPulse.Controls;

/// <summary>Low-frequency playback transition and fatal-error breadcrumbs.</summary>
public static class PlaybackUiDiagnostics
{
#if WINDOWS
    private static readonly object Gate = new();
    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LavPulse", "Diagnostics", "playback-ui.log");
#endif

    public static void Record(string area, string message)
    {
        System.Diagnostics.Debug.WriteLine($"LavPulse.{area}: {message}");
#if WINDOWS
        // This is not a frame trace. Only milestones and failures are written.
        // Never allow an unavailable diagnostic directory to break playback.
        try
        {
            lock (Gate)
            {
                string path = LogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} thread={Environment.CurrentManagedThreadId} {area}: {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("LavPulse diagnostic write failed: " + ex.Message); }
#endif
    }
}
