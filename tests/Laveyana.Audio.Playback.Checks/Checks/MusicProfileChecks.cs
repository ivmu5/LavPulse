using Laveyana.Audio.Playback;

internal static class MusicProfileChecks
{
    public static void Run()
    {
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { _ = new RhythmBandEvidence([],100,cancelled.Token); throw new InvalidOperationException("Cancelled empty band analysis succeeded."); }
            catch (OperationCanceledException) { }
            var empty = new RhythmBandEvidence([],100,default);
            Require(empty.Measure(0,0).Values.Length == 0,"Empty band evidence invented a sample.");
            try { _ = empty.ChoosePhase(0,50,120,0,100,true,cancelled.Token); throw new InvalidOperationException("Cancelled phase shortcut succeeded."); }
            catch (OperationCanceledException) { }
        }
        var signal = Enumerable.Range(0,1000).Select(i => new RhythmEnergy(i%50==0?1f:0f, i%25==0?.5f:0f,0)).ToArray();
        var evidence = new RhythmBandEvidence(signal,100,default);
        var full = evidence.Measure(0,signal.Length);
        foreach (var pair in new (double A,double B)[] { (120,120),(120,121),(120,125),(40,240) })
        {
            var selective = evidence.MeasurePair(0,signal.Length,pair.A,pair.B);
            Require(Math.Abs(selective.First-full.AtBpm(pair.A))<1e-12 && Math.Abs(selective.Second-full.AtBpm(pair.B))<1e-12,
                "Shared lag probes changed the periodicity score.");
        }
        LoudnessChecks.Run();
        Require(Type.GetType("Laveyana.Audio.Playback.TrackLoudness, Laveyana.Audio.Playback") == typeof(TrackLoudness) &&
            Type.GetType("Laveyana.Audio.Playback.LoudnessPoint, Laveyana.Audio.Playback") == typeof(LoudnessPoint),
            "Legacy loudness result types did not resolve through the Playback assembly.");
        MusicProfileModuleChecks.Run();
        CheckModuleIntegration();
        var malformedPcm=TrackWaveform.Analyze(new MalformedPcm(),default);
        Require(malformedPcm.Points.All(p=>float.IsFinite(p.Peak)&&p.Peak<=1&&
            float.IsFinite(p.Low)&&float.IsFinite(p.Mid)&&float.IsFinite(p.High))&&
            malformedPcm.MusicProfile!.IsValid(malformedPcm.TotalFrames),
            "Extreme custom PCM poisoned analysis.");
        var closest = RhythmReportReplay.Metrics([0, 4800], [4800], 4800);
        Require(closest.MaeMs == 0 && closest.R == 1 && closest.P == .5,
            "Timing error should use the closest maximum-cardinality match.");
        var twoPairs = RhythmReportReplay.Metrics([0, 3000], [2500, 5500], 3000);
        Require(twoPairs.F1 == 1 && Math.Abs(twoPairs.MaeMs - 2500 / 48d) < 1e-9,
            "Timing error minimization dropped a valid match.");
        var metrics=RhythmReportReplay.Metrics([0,48000,96000,200000],[0,48000,96000],4800);
        Require(metrics.F1==1&&metrics.MaeMs==0,"Unannotated tail biased regression metrics.");
        Console.WriteLine("OK: loudness, conservative meter, derived cache, compatibility and excerpt metrics.");
    }

    private static void CheckModuleIntegration()
    {
        Type[] forwarded = [typeof(TrackEnergyPoint), typeof(MusicSectionKind), typeof(TrackMusicSection),
            typeof(TrackMeterSection), typeof(TrackMusicProfile), typeof(MixCompatibility)];
        foreach (var type in forwarded)
            Require(Type.GetType(type.FullName + ", Laveyana.Audio.Playback") == type,
                "Legacy music profile type did not resolve through Playback: " + type.Name);
        var rhythm = new TrackBeatGrid(120, 0, .8f, [0, 24000, 48000, 72000])
        { BeatFrames = [0, 24000, 48000, 72000], Sections = [new(0, 96000, 120, .8f, 4, 4)] };
        var key = new TrackMusicalKey(9, MusicalMode.Minor, .8f, .9f, .2f, 8, 10);
        var waveform = new TrackWaveform([new(.6f,.2f,.2f,.1f), new(.7f,.5f,.2f,.1f), new(.6f,.2f,.2f,.1f), new(.7f,.5f,.2f,.1f)], 96000, 24000)
        { Rhythm = rhythm, MusicalKey = key };
        var input = new Laveyana.Audio.Analysis.MusicProfile.MusicProfileInput(waveform.Points, waveform.TotalFrames, waveform.FramesPerPoint)
        { Rhythm = rhythm, MusicalKey = key };
        var legacy = TrackMusicProfileAnalyzer.Derive(waveform);
        var direct = Laveyana.Audio.Analysis.MusicProfile.TrackMusicProfileAnalyzer.Derive(input);
        Require(System.Text.Json.JsonSerializer.Serialize(legacy) == System.Text.Json.JsonSerializer.Serialize(direct),
            "Playback adapter changed the derived profile.");
        waveform = waveform with { MusicProfile = legacy };
        input = input with { MusicProfile = direct };
        var actual = MixCompatibilityAnalyzer.Compare(waveform, 0, waveform, 24000);
        var expected = Laveyana.Audio.Analysis.MusicProfile.MixCompatibilityAnalyzer.Compare(input, 0, input, 24000);
        Require(actual == expected && actual.Score.HasValue && actual.Evidence > .99f,
            "Playback adapter changed the mix compatibility score or evidence.");
        Require(ReferenceEquals(legacy, TrackMusicProfileAnalyzer.Derive(waveform, legacy)),
            "Playback adapter rebuilt a current profile.");
        try { _ = TrackMusicProfileAnalyzer.Derive(null!); throw new InvalidOperationException("Null waveform accepted."); }
        catch (ArgumentNullException ex) when (ex.ParamName == "waveform") { }
    }

    public static void CheckNormalization(CachedTrack track, CachedTrack next)
    {
        var normalized = new CachedTrack(track.Name, track.Path, track.Waveform with
        {
            MusicProfile = new TrackMusicProfile { Loudness = new TrackLoudness(-8,-6,0,[]) }
        });
        using var queue = new QueueSource();
        queue.SetRepeatOne(true);
        queue.SetLoudnessNormalization(true);
        queue.SetFirst(normalized);
        float[] block = new float[PlaybackFormat.BlockFrames * PlaybackFormat.Channels];
        Require(queue.Read(block)>0&&Math.Abs(block[0]-.25*Math.Pow(10,-6d/20))<.0002,
            "Measured gain was not applied to the current deck.");
        queue.SetLoudnessNormalization(false);
        for(int i=0;i<30;i++)Require(queue.Read(block)>0,"Normalization interrupted playback.");
        Require(Math.Abs(block[0]-.25)<.0002,"Disabling normalization did not restore unity gain.");
        using var large = new QueueSource();
        large.SetAutoMix(false);
        large.SetFirst(track);
        float[] oversized = new float[PlaybackFormat.BlockFrames*PlaybackFormat.Channels*3];
        Require(large.Read(oversized)==oversized.Length/PlaybackFormat.Channels,
            "Oversized direct read exceeded the PCM scratch buffer.");
        large.SetCrossfadeDuration(100);
        Require(large.SetNext(next)&&large.RequestMix(),"Large-block mix was not armed.");
        Require(large.Read(oversized)==oversized.Length/PlaybackFormat.Channels &&
            oversized.All(float.IsFinite),"Oversized mix exceeded the PCM scratch buffer.");
        using var reader = new CachedPcmSource(track.Path,new DeckCursor(track.Waveform.TotalFrames,0));
        Array.Fill(oversized, -2f);
        Require(reader.ReadAtRate(oversized,1.25)==PlaybackFormat.BlockFrames &&
            oversized[PlaybackFormat.BlockFrames*PlaybackFormat.Channels]==-2f,
            "A direct oversized rate read exceeded the PCM buffer or wrote its unused tail.");
        try { reader.ReadAtRate(oversized,double.NaN); throw new InvalidOperationException("Invalid rate accepted."); }
        catch (ArgumentOutOfRangeException) { }
        Console.WriteLine("OK: optional deck loudness gain, smooth bypass and bounded large reads.");
    }

    private sealed class MalformedPcm : Laveyana.Audio.IPcmSource
    {
        private bool _read;
        public int SampleRate=>48000;
        public int Read(Span<float> destination)
        {
            if(_read)return 0;
            _read=true;
            for(int i=0;i<destination.Length;i++)
                destination[i]=(i%4) switch{0=>float.NaN,1=>float.MaxValue,2=>float.NegativeInfinity,_=>-float.MaxValue};
            return destination.Length/2;
        }
    }

    private static void Require(bool value,string message)
    {if(!value)throw new InvalidOperationException(message);}
}
