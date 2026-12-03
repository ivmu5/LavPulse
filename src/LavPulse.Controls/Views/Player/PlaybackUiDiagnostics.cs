namespace Laveyana.LavPulse.Controls;

/// <summary>A player event published on its caller's thread.</summary>
public readonly record struct PlaybackUiEvent(string Area, string? Message = null, double? Measurement = null, Exception? Failure = null);

/// <summary>Publishes the application's own playback and UI breadcrumbs.</summary>
public static class PlaybackUiDiagnostics
{
    /// <summary>Subscribers should return promptly and perform storage work on a worker.</summary>
    public static event Action<PlaybackUiEvent>? Captured;

    public static void Record(string area, string message) => Captured?.Invoke(new(area, message));

    public static void Measure(string area, string message, double milliseconds) =>
        Captured?.Invoke(new(area, message, milliseconds));

    public static void RecordFailure(string area, Exception failure) => Captured?.Invoke(new(area, Failure: failure));
}
