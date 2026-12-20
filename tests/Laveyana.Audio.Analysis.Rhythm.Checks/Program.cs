// The linked baseline tests refer to the rate by its legacy name.
global using PlaybackFormat = Laveyana.Audio.CanonicalPcmFormat;

internal static partial class Program
{
    private static void Main()
    {
        RhythmEnvelopeChecks.Run();
        CheckRhythmContinuity();
        CheckLinearLagDots();
        CheckDiscretePhaseCosts();
        CheckAuditFirWindow();
        Console.WriteLine("OK: standalone rhythm algorithm checks.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
