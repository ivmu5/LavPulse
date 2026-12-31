using Laveyana.Audio.Playback;
using Laveyana.Audio.Analysis.MusicProfile;
using System.Text.Json;
using TrackMusicProfileAnalyzer = Laveyana.Audio.Analysis.MusicProfile.TrackMusicProfileAnalyzer;
using MixCompatibilityAnalyzer = Laveyana.Audio.Analysis.MusicProfile.MixCompatibilityAnalyzer;

internal static class MusicProfileModuleChecks
{
    public static void Run()
    {
        var points=Enumerable.Range(0,400).Select(i=>new WaveformPoint(.6f,i%12==0?.6f:.2f,.2f,.1f)).ToArray();
        // 125 BPM grid, 4 pulses/bar, exact 40ms peak bins.
        const int hop=1920, beatHop=12, count=32;
        long[] beats=Enumerable.Range(0,count).Select(i=>(long)i*beatHop*hop).ToArray();
        for(int i=0;i<count;i++)points[i*beatHop]=new(.7f,i%4==0?.7f:.18f,.2f,.1f);
        var rhythm=new TrackBeatGrid(125,0,.8f,beats)
        {BeatFrames=beats,Sections=[new(0,400L*hop,125,.8f,count,count)]};
        var waveform=new MusicProfileInput(points,400L*hop,hop){Rhythm=rhythm};
        var profile=TrackMusicProfileAnalyzer.Derive(waveform);
        Require(profile.IsValid(waveform.TotalFrames)&&profile.Meter.Length==1&&
            profile.Meter[0].PulsesPerBar==4&&profile.Meter[0].Downbeats.SequenceEqual(beats.Where((_,i)=>i%4==0)),
            "Distinct repeated accents did not produce the expected meter hypothesis.");
        CheckShortAndAmbiguousMeter();
        CheckConservativeStructure();
        CheckDurationWeightedEnergy();
        CheckLocalLoudnessCompatibility();
        var invalidMeter = waveform with { Rhythm = rhythm with { Sections = [rhythm.Sections[0] with { Bpm = double.NaN }] } };
        Require(TrackMusicProfileAnalyzer.Derive(invalidMeter).Meter.Length == 0,
            "A nonfinite tempo produced a meter hypothesis.");
        // Repeated and smaller sections must not read stale accent scratch.
        var longBeats = Enumerable.Range(0,72).Select(i => (long)i*beatHop*hop).ToArray();
        var longPoints = Enumerable.Repeat(new WaveformPoint(.6f,.2f,.2f,.1f),880).ToArray();
        for (int i=0;i<longBeats.Length;i++)
            longPoints[i*beatHop] = new(.7f,i%4==0?.7f:.18f,.2f,.1f);
        var longWave = new MusicProfileInput(longPoints,880L*hop,hop)
        {
            Rhythm = rhythm with { BeatFrames=longBeats, TransientFrames=longBeats, Sections=[
                new(0,28L*beatHop*hop,125,.8f,28,28),
                new(28L*beatHop*hop,52L*beatHop*hop,125,.8f,24,24),
                new(52L*beatHop*hop,880L*hop,125,.8f,20,20)] }
        };
        var longProfile = TrackMusicProfileAnalyzer.Derive(longWave);
        Require(longProfile.IsValid(longWave.TotalFrames) && longProfile.Meter.Length==3 &&
            longProfile.Meter.SelectMany(m=>m.Downbeats).SequenceEqual(longBeats.Where((_,i)=>i%4==0)),
            "Reused accent scratch changed section downbeats.");
        var flat=waveform with{Points=points.Select(_=>new WaveformPoint(.6f,.3f,.2f,.1f)).ToArray()};
        Require(TrackMusicProfileAnalyzer.Derive(flat).Meter.Length==0,"Uniform accents invented a bar.");
        var gapBeats=beats.Where((_,i)=>i!=10).ToArray();
        var gap=waveform with{Rhythm=rhythm with{BeatFrames=gapBeats}};
        Require(TrackMusicProfileAnalyzer.Derive(gap).Meter.Length==0,
            "A missing beat rotated the inferred bar phase.");
        Require(!(profile with{Meter=[profile.Meter[0] with{Downbeats=[0,0]}]}).IsValid(waveform.TotalFrames),
            "Duplicate downbeat passed profile validation.");
        Require(!(profile with{LocalKeyVersion=int.MaxValue}).IsValid(waveform.TotalFrames),
            "Unknown future profile version passed validation.");
        Require(ReferenceEquals(profile,TrackMusicProfileAnalyzer.Derive(waveform,profile)),
            "A current derived profile was recomputed.");
        var key=new TrackMusicalKey(9,MusicalMode.Minor,.8f,.9f,.2f,8,10);
        var withKey=waveform with{MusicalKey=key,MusicProfile=profile with{LocalKeys=[new(0,10000,key)]}};
        var match=MixCompatibilityAnalyzer.Compare(withKey,0,withKey,0);
        Require(match.Score is float score&&score>.99f&&match.Evidence>.99f,"Identical tracks were not compatible.");
        var halfTempo = new MusicProfileInput([], waveform.TotalFrames, hop)
        {
            Rhythm = new TrackBeatGrid(62.5,0,.8f,[]) { BeatFrames = [0,46080,92160,138240] }
        };
        Require(MixCompatibilityAnalyzer.Compare(withKey,0,halfTempo,0).Tempo is float halfScore && halfScore > .999f &&
            MixCompatibilityAnalyzer.Compare(halfTempo,0,withKey,0).Tempo is float doubleScore && doubleScore > .999f,
            "Octave-equivalent tempo compatibility changed.");
        var uncertain=withKey with{MusicProfile=profile with{LocalKeys=[new(0,10000,null)]}};
        Require(MixCompatibilityAnalyzer.Compare(withKey,0,uncertain,0).Harmony is null,
            "An uncertain local key was incorrectly replaced by a global harmony match.");
        Require(MixCompatibilityAnalyzer.Compare(withKey,-1,withKey,0).Score is null,
            "An out-of-range transition was scored.");
        var invalidEnergy=withKey with{MusicProfile=profile with
        {Energy=[new(0,waveform.TotalFrames,float.NaN,0,0)]}};
        Require(MixCompatibilityAnalyzer.Compare(withKey,0,invalidEnergy,0).Energy is null,
            "A nonfinite energy value contaminated compatibility.");
        var restored=TrackMusicProfileAnalyzer.Derive(waveform,profile with{EnergyVersion=1});
        Require(restored.EnergyVersion==TrackMusicProfile.CurrentEnergyVersion&&ReferenceEquals(restored.Meter,profile.Meter),
            "Updating energy forced a redundant meter analysis.");
        var malformed=TrackMusicProfileAnalyzer.Derive(waveform,profile with{Energy=null!});
        Require(malformed.IsValid(waveform.TotalFrames),"Invalid current-version profile was reused.");
        // Two 40ms points, but only one frame represented by the final loud bin.
        var partial=new MusicProfileInput([new(.1f,0,.1f,0),new(1,1,0,0)],1921,1920);
        var partialProfile=TrackMusicProfileAnalyzer.Derive(partial);
        Require(partialProfile.Energy.Length==1&&partialProfile.Energy[0].BassShare<.01f,
            "Partial waveform interval was lost.");
        var empty = new MusicProfileInput([], 0, hop);
        var emptyProfile = TrackMusicProfileAnalyzer.Derive(empty);
        Require(emptyProfile.IsValid(0) && emptyProfile.HasCurrentDerived &&
            emptyProfile.Energy.Length == 0 && emptyProfile.Meter.Length == 0 &&
            emptyProfile.Structure.Length == 0, "Empty input invented music features.");
        var unknown = new MusicProfileInput([], 100, hop);
        Require(MixCompatibilityAnalyzer.Compare(unknown, 0, unknown, 0) == new MixCompatibility(null, 0, null, null, null),
            "Unknown features produced a compatibility score.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { _ = TrackMusicProfileAnalyzer.Derive(waveform, profile, cancelled.Token); throw new InvalidOperationException("Cancelled cached derivation succeeded."); }
        catch (OperationCanceledException) { }
        var measured = profile with
        {
            EnergyVersion = 0,
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion,
            LocalKeys = [new(0, 10000, key)],
            LoudnessVersion = TrackLoudness.Version,
            Loudness = new TrackLoudness(-12, -3, 5, [])
        };
        var upgraded = TrackMusicProfileAnalyzer.Derive(waveform, measured);
        Require(ReferenceEquals(upgraded.LocalKeys, measured.LocalKeys) && ReferenceEquals(upgraded.Loudness, measured.Loudness),
            "Derived profile regeneration discarded audio-derived features.");
        string json = JsonSerializer.Serialize(upgraded);
        var roundTrip = JsonSerializer.Deserialize<TrackMusicProfile>(json)!;
        Require(roundTrip.IsValid(waveform.TotalFrames) && JsonSerializer.Serialize(roundTrip) == json &&
            !json.Contains("HasCurrentDerived", StringComparison.Ordinal), "Profile JSON contract changed.");
        Console.WriteLine("OK: standalone music profile, meter, cache reuse, compatibility and JSON checks.");
    }

    private static void CheckShortAndAmbiguousMeter()
    {
        static MusicProfileInput Make(int count, int accentPeriod)
        {
            const int hop = 1920, beatHop = 12;
            long[] beats = Enumerable.Range(0,count).Select(i => (long)i*beatHop*hop).ToArray();
            var points = Enumerable.Repeat(new WaveformPoint(.6f,.2f,.2f,.1f),count*beatHop).ToArray();
            for(int i=0;i<count;i++)
                points[i*beatHop] = new(.7f,i%accentPeriod==0?.7f:.18f,.2f,.1f);
            long total = (long)points.Length*hop;
            return new MusicProfileInput(points,total,hop)
            {
                Rhythm = new TrackBeatGrid(125,0,.8f,beats)
                { BeatFrames=beats, Sections=[new(0,total,125,.8f,count,count)] }
            };
        }

        var ternary = Make(15,3);
        var profile = TrackMusicProfileAnalyzer.Derive(ternary);
        var beats = ternary.Rhythm!.BeatFrames;
        Require(profile.Meter.Length == 1 && profile.Meter[0].PulsesPerBar == 3 &&
            profile.Meter[0].Downbeats.SequenceEqual(beats.Where((_,i) => i%3==0)) &&
            profile.IsValid(ternary.TotalFrames),
            "Five complete ternary bars were incorrectly excluded.");
        Require(TrackMusicProfileAnalyzer.Derive(Make(14,3)).Meter.Length == 0,
            "A partial fifth ternary bar passed the minimum-bar gate.");
        Require(TrackMusicProfileAnalyzer.Derive(Make(24,2)).Meter.Length == 0,
            "Equal competing strong phases produced a forced bar start.");

        // Version only the derived meter. Existing audio-derived features and
        // unrelated derived arrays do not need recomputation or migration.
        var stale = profile with
        {
            MeterVersion = 1, Meter = [],
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion,
            LocalKeys = [new(0,10000,new TrackMusicalKey(9,MusicalMode.Minor,.8f,.9f,.2f,8,10))],
            LoudnessVersion = TrackLoudness.Version,
            Loudness = new TrackLoudness(-12,-3,5,[])
        };
        Require(stale.IsValid(ternary.TotalFrames) && !stale.HasCurrentDerived,
            "The previous derived meter version is no longer readable.");
        var updated = TrackMusicProfileAnalyzer.Derive(ternary,stale);
        Require(updated.HasCurrentDerived && updated.Meter[0].Downbeats.SequenceEqual(profile.Meter[0].Downbeats) &&
            ReferenceEquals(updated.Energy,stale.Energy) && ReferenceEquals(updated.Structure,stale.Structure) &&
            ReferenceEquals(updated.LocalKeys,stale.LocalKeys) && ReferenceEquals(updated.Loudness,stale.Loudness),
            "Updating the meter unnecessarily discarded or recalculated unrelated profile features.");
    }

    private static void CheckConservativeStructure()
    {
        const int second = 48000;
        static TrackEnergyPoint Point(int start, int end, float energy, float bass = .4f, float attacks = 2) =>
            new(start * 48000L, end * 48000L, energy, bass, attacks);
        var energy = new TrackEnergyPoint[]
        {
            Point(0,4,.2f), Point(4,8,.3f), Point(8,12,.45f),
            Point(12,16,.8f), Point(16,17,.9f), Point(17,21,.01f),
            Point(21,25,0,0,0), Point(25,29,0,0,1), Point(33,37,.02f)
        };
        var localKeys = new TrackKeySection[] { new(0, 37L * second, null) };
        var loudness = new TrackLoudness(-12,-3,5,[]);
        // Simulate a previous profile: semantic guesses are stale, all other
        // derived/audio features are valid and need not be recomputed.
        var stale = new TrackMusicProfile
        {
            MeterVersion = TrackMusicProfile.CurrentMeterVersion,
            EnergyVersion = TrackMusicProfile.CurrentEnergyVersion,
            StructureVersion = 1,
            Energy = energy,
            Structure = [new(0, 4L * second, MusicSectionKind.Intro, .2f)],
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion,
            LocalKeys = localKeys,
            LoudnessVersion = TrackLoudness.Version,
            Loudness = loudness
        };
        MusicProfileInput input = new([],37L * second,1920);
        Require(stale.IsValid(input.TotalFrames) && !stale.HasCurrentDerived,
            "Legacy structural labels are no longer readable as stale results.");
        var derived = TrackMusicProfileAnalyzer.Derive(input,stale);
        Require(derived.IsValid(input.TotalFrames) && derived.HasCurrentDerived &&
            ReferenceEquals(derived.Energy,energy) && ReferenceEquals(derived.Meter,stale.Meter) &&
            ReferenceEquals(derived.LocalKeys,localKeys) && ReferenceEquals(derived.Loudness,loudness),
            "Refreshing structure unnecessarily recomputed unrelated features.");
        var sections = derived.Structure;
        Require(sections.Select(section => (section.StartFrame / second,section.EndFrame / second,section.Kind))
            .SequenceEqual(new (long,long,MusicSectionKind)[]
            {
                (0,8,MusicSectionKind.Unknown), (8,12,MusicSectionKind.Unknown),
                (12,17,MusicSectionKind.HighEnergy), (17,21,MusicSectionKind.Unknown),
                (21,25,MusicSectionKind.Silence), (25,29,MusicSectionKind.Unknown),
                (33,37,MusicSectionKind.Unknown)
            }), "Coarse boundaries were erased, a gap was bridged, or an unsupported semantic label was emitted.");
        Require(Math.Abs(sections[0].Energy - .25f) < 1e-6f &&
            Math.Abs(sections[2].Energy - .82f) < 1e-6f,
            "Section mean ignored represented duration.");
        Require(ReferenceEquals(derived,TrackMusicProfileAnalyzer.Derive(input,derived)),
            "A current structural profile was rebuilt.");
        // A labelled magnitude-only control checks exact transitions using
        // raw waveform input, not a second implementation of the segmenter.
        var points = new float[] { 0,0,.1f,.1f,.45f,.45f,.8f,.8f,.1f }
            .Select(v => new WaveformPoint(v,v,v,v)).ToArray();
        const int window = 4 * second;
        MusicProfileInput fresh = new(points,(long)points.Length * window,window);
        var freshProfile = TrackMusicProfileAnalyzer.Derive(fresh);
        Require(freshProfile.IsValid(fresh.TotalFrames) && freshProfile.Structure
            .Select(section => (section.StartFrame / window,section.EndFrame / window,section.Kind))
            .SequenceEqual(new (long,long,MusicSectionKind)[]
            {
                (0,2,MusicSectionKind.Silence), (2,4,MusicSectionKind.Unknown),
                (4,6,MusicSectionKind.Unknown), (6,8,MusicSectionKind.HighEnergy),
                (8,9,MusicSectionKind.Unknown)
            }), "Known intensity transitions were lost or given invented musical semantics.");
        Require((int)MusicSectionKind.Silence == 0 && (int)MusicSectionKind.Steady == 6 &&
            (int)MusicSectionKind.Unknown == 7 &&
            JsonSerializer.Deserialize<TrackMusicProfile>(JsonSerializer.Serialize(derived))!.IsValid(input.TotalFrames),
            "Structural label serialization or legacy numeric values changed.");
    }

    private static void CheckDurationWeightedEnergy()
    {
        const int window = 4 * 48000;
        MusicProfileInput shortTail = new([new(.5f,.5f,.5f,.5f),new(.02f,.02f,.02f,.02f)],window+1L,window);
        var profile = TrackMusicProfileAnalyzer.Derive(shortTail);
        Require(profile.IsValid(shortTail.TotalFrames) && profile.Energy.Length == 2 &&
            profile.Energy[0].Energy == 1 && Math.Abs(profile.Energy[1].Energy - .04f) < 1e-6f,
            "One frame controlled the percentile of a four-second track.");
        MusicProfileInput loudTail = new([new(.1f,.1f,.1f,.1f),new(.9f,.9f,.9f,.9f)],window+1L,window);
        var tail = TrackMusicProfileAnalyzer.Derive(loudTail);
        Require(tail.IsValid(loudTail.TotalFrames) && tail.Energy[0].Energy == 1 && tail.Energy[1].Energy == 1,
            "A one-frame loud tail changed the represented 90th percentile.");
        var points = Enumerable.Range(1,10).Select(i => new WaveformPoint(i/10f,i/10f,i/10f,i/10f)).ToArray();
        MusicProfileInput regular = new(points,10L*window,window);
        var percentile = TrackMusicProfileAnalyzer.Derive(regular);
        Require(Math.Abs(percentile.Energy[0].Energy - 1f/9) < 1e-6f &&
            percentile.Energy[8].Energy == 1 && percentile.Energy[9].Energy == 1,
            "Exact cumulative 90 percent did not select the ninth equal-duration interval.");

        var keys = new TrackKeySection[] { new(0,shortTail.TotalFrames,null) };
        var loudness = new TrackLoudness(-14,-4,null,[]);
        var stale = profile with
        {
            EnergyVersion = 2,
            Energy = [profile.Energy[0],profile.Energy[1] with { Energy=.64f }],
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion, LocalKeys = keys,
            LoudnessVersion = TrackLoudness.Version, Loudness = loudness
        };
        Require(stale.IsValid(shortTail.TotalFrames) && !stale.HasCurrentDerived,
            "Previous energy revision became unreadable.");
        var updated = TrackMusicProfileAnalyzer.Derive(shortTail,stale);
        Require(updated.HasCurrentDerived && updated.IsValid(shortTail.TotalFrames) &&
            updated.Energy.SequenceEqual(profile.Energy) &&
            !ReferenceEquals(updated.Structure,stale.Structure) &&
            ReferenceEquals(updated.Meter,stale.Meter) && ReferenceEquals(updated.LocalKeys,keys) &&
            ReferenceEquals(updated.Loudness,loudness),
            "Energy refresh failed to refresh dependent structure or discarded unrelated evidence.");
    }

    private static void CheckLocalLoudnessCompatibility()
    {
        const int second = 48000;
        MusicProfileInput input = new([],5L*second,1920);
        var profile = new TrackMusicProfile
        {
            LoudnessVersion = TrackLoudness.Version,
            Loudness = new TrackLoudness(-11,-3,null,[new(3L*second,-20)]),
            Energy = [new(0,5L*second,.5f,.4f,2)]
        };
        MusicProfileInput outgoing = input with { MusicProfile = profile };
        MusicProfileInput incoming = input with
        {
            MusicProfile = profile with { Loudness = new TrackLoudness(-25,-6,null,[new(3L*second,-14)]) }
        };
        var comparison = MixCompatibilityAnalyzer.Compare(outgoing,second,incoming,second);
        Require(comparison.LocalLoudnessDeltaDb == 6 &&
            MixCompatibilityAnalyzer.Compare(incoming,second,outgoing,second).LocalLoudnessDeltaDb == -6 &&
            comparison.Energy == 1 && comparison.Score == 1 && Math.Abs(comparison.Evidence-.2f) < 1e-6f,
            "Local loudness was mixed into the relative-energy score or used integrated loudness.");
        var missing = MixCompatibilityAnalyzer.Compare(outgoing,second,incoming,3L*second);
        var floor = incoming with
        {
            MusicProfile = incoming.MusicProfile! with { Loudness = new TrackLoudness(-20,-6,null,[new(3L*second,-120)]) }
        };
        Require(missing.LocalLoudnessDeltaDb is null &&
            MixCompatibilityAnalyzer.Compare(outgoing,second,floor,second).LocalLoudnessDeltaDb is null &&
            MixCompatibilityAnalyzer.Compare(outgoing,second,
                incoming with { MusicProfile = incoming.MusicProfile! with { LoudnessVersion = 0 } },second).LocalLoudnessDeltaDb is null &&
            !JsonSerializer.Serialize(missing).Contains("LocalLoudnessDeltaDb",StringComparison.Ordinal),
            "Unmeasured, stale or floor-limited loudness was promoted to exact evidence.");
    }

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}
