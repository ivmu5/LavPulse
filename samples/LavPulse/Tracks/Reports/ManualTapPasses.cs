using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Separates capture attempts without relying on wall-clock ordering for new taps.</summary>
internal static class ManualTapPasses
{
    public static IEnumerable<ManualBeatTap[]> Split(IReadOnlyList<ManualBeatTap> taps)
    {
        var pass = new List<ManualBeatTap>();
        ManualBeatTap? previous = null;
        foreach (var tap in taps)
        {
            if (previous is { } prior && (tap.PassId != prior.PassId ||
                tap.Frame <= prior.Frame || tap.Frame - prior.Frame > 3.2 * PlaybackFormat.SampleRate ||
                (tap.PassId is null && (tap.PressedAtUtc < prior.PressedAtUtc ||
                    tap.PressedAtUtc - prior.PressedAtUtc > TimeSpan.FromSeconds(5)))))
            {
                yield return pass.ToArray();
                pass.Clear();
            }
            pass.Add(tap);
            previous = tap;
        }
        if (pass.Count != 0) yield return pass.ToArray();
    }

    /// <summary>Newest attempt owns its observed range; previous raw taps are never removed.</summary>
    public static ManualBeatTap[] Effective(IReadOnlyList<ManualBeatTap> taps)
    {
        var active = new List<ManualBeatTap>();
        foreach (var pass in Split(taps))
        {
            // Small boundary padding prevents a mistimed previous press next
            // to the first/last new press from becoming a second reference.
            const long padding = PlaybackFormat.SampleRate * 180L / 1000;
            long start = Math.Max(0, pass[0].Frame - padding);
            long end = pass[^1].Frame > long.MaxValue - padding ? long.MaxValue : pass[^1].Frame + padding;
            active.RemoveAll(t => t.Frame >= start && t.Frame <= end);
            active.AddRange(pass);
        }
        return active.OrderBy(t => t.Frame).ToArray();
    }
}
