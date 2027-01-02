using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckFourDeckDj(string directory)
    {
        var a = MakeTrack(directory, "dj-a", 8192, 0);
        var b = MakeTrack(directory, "dj-b", 0, 8192);
        var c = MakeTrack(directory, "dj-c", 4096, 4096);
        var d = MakeTrack(directory, "dj-d", 4096, -4096);
        var reference = new CachedTrack(b.Name, b.Path,
            b.Waveform with { Rhythm = ManualTestGrid(b.Waveform.TotalFrames, 0, Rate / 2) });
        var matched = new CachedTrack(c.Name, c.Path,
            c.Waveform with { Rhythm = ManualTestGrid(c.Waveform.TotalFrames, 6000, 26400) });
        using var session = new DjPlaybackSession();
        var samples = new float[BlockSize * PlaybackFormat.Channels];
        void Render(int blocks = 1)
        {
            for (int n = 0; n < blocks; n++)
                Require(session.Render(samples) == BlockSize, "DJ output stopped during a prepared or paused state.");
        }
        foreach (var deck in Enum.GetValues<DjDeck>()) Require(session.SetVolume(deck, .5f), "Deck gain was rejected.");
        Require(session.Load(DjDeck.A, a) && session.Load(DjDeck.B, reference) &&
            session.Load(DjDeck.D, d) && session.Seek(DjDeck.A, 12345), "Independent DJ loading failed.");
        Render(2);
        Require(samples.All(sample => sample == 0) && session.Snapshot.A.Position == 12345 &&
            session.Snapshot.B.Position == 0 && session.Snapshot.D.Position == 0,
            "A prepared deck rendered audio or advanced its position.");
        Require(session.SetPlaying(DjDeck.B, true), "Cannot start a selected deck.");
        Render(2);
        Require(Math.Abs(samples[^2]) < .00001f && Math.Abs(samples[^1] - .125f) < .00001f &&
            session.Snapshot.B.Position == 2 * BlockSize && session.Snapshot.A.Position == 12345,
            "The selected deck did not play independently.");
        Require(session.Load(DjDeck.C, matched, DjDeck.B) &&
            session.Snapshot.C.Position == 6000 && Math.Abs(session.Snapshot.C.Rate - 1.1) < .001,
            "Loading against the active reference did not match tempo.");
        Require(!session.Load(DjDeck.B, a), "A playing deck was overwritten.");
        Require(session.SetPlaying(DjDeck.A, true) && session.SetPlaying(DjDeck.C, true) &&
            session.SetPlaying(DjDeck.D, true), "Four independent decks could not start.");
        Render(4);
        Require(Math.Abs(samples[^2] - .25f) < .001f && Math.Abs(samples[^1] - .125f) < .001f &&
            session.Snapshot.C.Position > 6000 + 4 * BlockSize,
            "The four-deck master omitted a source or lost the requested tempo.");
        long beforeMute = session.Snapshot.C.Position;
        Require(session.SetVolume(DjDeck.C, 0), "Cannot mute an independent deck.");
        Render(2);
        Require(session.Snapshot.C.Position > beforeMute && Math.Abs(samples[^2] - .1875f) < .001f &&
            Math.Abs(samples[^1] - .0625f) < .001f, "Muted deck contributed audio or ceased advancing.");
        Require(session.SetPlaying(DjDeck.A, false) && session.Seek(DjDeck.A, 5000), "Cannot pause and seek a deck.");
        long before = session.Snapshot.B.Position;
        Render(2);
        Require(session.Snapshot.A.Position == 5000 && session.Snapshot.B.Position > before,
            "Paused edits stopped another deck or advanced the prepared position.");
        Require(session.Load(DjDeck.A, d), "A stopped deck could not be replaced.");
        Require(session.Snapshot.A.Track == d && !session.Snapshot.A.IsPlaying, "Replacement automatically played.");
        Console.WriteLine("OK: four DJ decks, silence, independent transport, tempo matching, gain and replacement.");
    }
}
