using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

internal static class TrackAnalysisStoreChecks
{
    public static async Task RunAsync(string root)
    {
        var media = new ContentAddressedMediaStore(Path.Combine(root, "media"));
        var store = new TrackAnalysisStore(new QueueLibraryStore(root));
        var track = await media.CopyAsync(TrackFile.FromStream("original.oga",
            () => Task.FromResult<Stream>(new MemoryStream([1, 3, 5]))), default);
        var alias = track with { Name = "alias.ogg" };
        var external = track with { LocalPath = Path.Combine(root, Path.GetFileName(track.LocalPath!)) };
        File.Copy(track.LocalPath!, external.LocalPath!);
        string manifest = Path.Combine(store.DirectoryPath, Path.GetFileNameWithoutExtension(track.LocalPath) + ".json");

        Require(!store.Exists(track) && await store.ReadAsync(track, default) is null &&
            await store.ReadPcmReferenceAsync(track, default) == (0L, null),
            "A missing analysis manifest was not a cache miss.");

        const string fixture = """
            {
              "TotalFrames": 48000,
              "FramesPerPoint": 48000,
              "Points": [{"Peak": 0.5, "Low": 0.2, "Mid": 0.3, "High": 0.4}],
              "AudioInfo": null,
              "PcmFile": "lavpulse-saved.pcm",
              "Rhythm": {"Bpm": 120, "FirstBeatFrame": 0, "Confidence": 0.8, "TransientFrames": [0],
                "BeatFrames": [], "PredictedBeatFrames": [], "BeatEstimates": [], "Sections": [], "RhythmHypotheses": [],
                "Windows": [], "CandidateOnsets": 0, "OnsetDiagnostics": [], "AnalysisStatus": "", "HasBeatGrid": false},
              "MusicalKey": null,
              "LastAnalysis": {"CompletedUtc": "2025-01-02T03:04:05+00:00", "AnalyzerVersion": "legacy", "Mode": "Scan",
                "Platform": "test", "Architecture": "X64", "ParallelKey": false, "PreparationMs": 12,
                "Timing": {"DecodeAndFeaturesMs": 4, "RhythmMs": 2, "FinalizeMs": 1, "TotalMs": 7}, "DecoderBackend": "decoder"}
            }
            """;
        Directory.CreateDirectory(store.DirectoryPath);
        await File.WriteAllTextAsync(manifest, fixture);
        var saved = await store.ReadAsync(alias, default) ?? throw new InvalidOperationException("The legacy fixture was rejected.");
        Require(saved is { TotalFrames: 48000, MusicProfile: null, PcmFile: "lavpulse-saved.pcm", Rhythm.Bpm: 120.0 } &&
            saved.Points.Single().Peak == .5f && saved.LastAnalysis is { AnalyzerVersion: "legacy", Timing.TotalMs: 7 },
            "Legacy analysis fields or the Ogg alias changed.");

        var reference = await store.ReadPcmReferenceAsync(track, default);
        var details = await store.ReadStorageDetailsAsync(track, default);
        Require(reference == (Encoding.UTF8.GetByteCount(fixture), saved.PcmFile) &&
            details.ManifestBytes == reference.ManifestBytes && details.PcmFile == reference.PcmFile &&
            details.Parts.Sum(part => part.Bytes) + details.StructureBytes == reference.ManifestBytes &&
            details is { Partial: false, TotalFrames: 48000, WaveformPoints: 1, Bpm: 120.0 } &&
            details.LastAnalysis == saved.LastAnalysis && await store.ReadLastRunAsync(track, default) == saved.LastAnalysis,
            "The selective readers did not preserve the saved references, statistics or byte accounting.");

        Require(!store.Exists(external) && await store.ReadAsync(external, default) is null &&
            await store.ReadPcmReferenceAsync(external, default) == (0L, null),
            "An external file with the same basename gained access to library analysis.");
        await ThrowsAsync<ArgumentException>(() => store.WriteAsync(external, saved, default));
        await ThrowsAsync<ArgumentException>(() => Task.Run(() => store.Delete(external)));

        await store.WriteAsync(alias, saved, default);
        string committed = await File.ReadAllTextAsync(manifest);
        Require(committed == JsonSerializer.Serialize(saved) &&
            JsonNode.Parse(committed)!["LastAnalysis"]!["Timing"]!["TotalMs"]!.GetValue<double>() == 7,
            "The v13 writer changed its JSON fields or emitted a Playback waveform.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => store.WriteAsync(track, saved with { PcmFile = null }, cancelled.Token));
        await ThrowsAsync<OperationCanceledException>(() => store.ReadPcmReferenceAsync(track, cancelled.Token));
        var nonfinite = saved with { Points = [new(float.NaN, 0, 0, 0)] };
        await ThrowsAsync<ArgumentException>(() => store.WriteAsync(track, nonfinite, default));
        Require(await File.ReadAllTextAsync(manifest) == committed &&
            !Directory.EnumerateFiles(store.DirectoryPath, "*.tmp").Any(),
            "Cancellation or failed serialization changed a prior manifest or left temporary files.");

        await store.WriteAsync(track, saved with { MusicProfile = new() { LocalKeyVersion = int.MaxValue } }, default);
        Require(await store.ReadAsync(track, default) is { MusicProfile: null, Rhythm: not null, PcmFile: "lavpulse-saved.pcm" },
            "An invalid optional profile invalidated the core cache.");

        // A future/damaged independent feature must not discard valid PCM,
        // loudness, key, meter or energy belonging to another revision.
        var profile = new TrackMusicProfile
        {
            MeterVersion = TrackMusicProfile.CurrentMeterVersion, Meter = [new(0,48000,4,.8f,[0])],
            EnergyVersion = TrackMusicProfile.CurrentEnergyVersion, Energy = [new(0,48000,.5f,.3f,2)],
            StructureVersion = TrackMusicProfile.CurrentStructureVersion,
            Structure = [new(0,48000,MusicSectionKind.Unknown,.5f)],
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion,
            LocalKeys = [new(0,48000,new TrackMusicalKey(0,MusicalMode.Major,.7f,.8f,.2f,8,9))],
            LoudnessVersion = TrackLoudness.Version, Loudness = new TrackLoudness(-15,-4,3,[])
        };
        Require(profile.IsValid(saved.TotalFrames), "Independent recovery fixture is invalid.");
        var future = saved with { MusicProfile = profile with { EnergyVersion = int.MaxValue } };
        await store.WriteAsync(track, future, default);
        string futureBytes = await File.ReadAllTextAsync(manifest);
        var recovered = await store.ReadAsync(track, default);
        Require(recovered is { MusicProfile: { EnergyVersion: 0, Energy.Length: 0,
            StructureVersion: 0, Structure.Length: 0 }, PcmFile: "lavpulse-saved.pcm", Rhythm: not null } &&
            recovered.MusicProfile.Meter.Length == 1 && recovered.MusicProfile.LocalKeys.SequenceEqual(profile.LocalKeys) &&
            recovered.MusicProfile.Loudness?.IntegratedLufs == profile.Loudness.IntegratedLufs &&
            await File.ReadAllTextAsync(manifest) == futureBytes,
            "Future energy invalidated independent evidence or changed the saved manifest.");
        var rebuilt = Laveyana.Audio.Analysis.MusicProfile.TrackMusicProfileAnalyzer.Derive(
            new Laveyana.Audio.Analysis.MusicProfile.MusicProfileInput(saved.Points,saved.TotalFrames,saved.FramesPerPoint)
            { Rhythm = saved.Rhythm }, recovered!.MusicProfile);
        Require(rebuilt.IsValid(saved.TotalFrames) && rebuilt.HasCurrentDerived &&
            ReferenceEquals(rebuilt.Meter,recovered.MusicProfile!.Meter) &&
            ReferenceEquals(rebuilt.LocalKeys,recovered.MusicProfile.LocalKeys) &&
            ReferenceEquals(rebuilt.Loudness,recovered.MusicProfile.Loudness),
            "Partial cache refresh discarded independent features.");

        await store.WriteAsync(track, saved with { MusicProfile = profile with
        { Meter = [profile.Meter[0] with { Downbeats = [0,0] }],
            Loudness = new TrackLoudness(-1000,-4,3,[]) } }, default);
        var partial = (await store.ReadAsync(track, default))?.MusicProfile;
        Require(partial is { MeterVersion: 0, Meter.Length: 0, LoudnessVersion: 0, Loudness: null } &&
            partial.Energy.SequenceEqual(profile.Energy) && partial.Structure.SequenceEqual(profile.Structure) &&
            partial.LocalKeys.SequenceEqual(profile.LocalKeys),
            "Damaged meter or loudness discarded valid unrelated timelines.");

        // Rebinding PCM preserves new fields that this reader cannot interpret.
        var rawFuture = JsonNode.Parse(futureBytes)!.AsObject();
        rawFuture["FutureField"] = new JsonObject { ["Revision"] = 99 };
        rawFuture["MusicProfile"]!["FutureEvidence"] = new JsonArray(1,2,3);
        await File.WriteAllTextAsync(manifest,rawFuture.ToJsonString());
        string beforeRebind = await File.ReadAllTextAsync(manifest);
        Require(!await store.TryRebindPcmReferenceAsync(track, saved.TotalFrames+1, "lavpulse-new.pcm", default),
            "PCM was rebound to a different frame count.");
        await ThrowsAsync<ArgumentException>(() => store.TryRebindPcmReferenceAsync(track, saved.TotalFrames, "../outside.pcm", default));
        await ThrowsAsync<OperationCanceledException>(() => store.TryRebindPcmReferenceAsync(track, saved.TotalFrames, "lavpulse-new.pcm", cancelled.Token));
        Require(await File.ReadAllTextAsync(manifest) == beforeRebind,
            "A rejected rebind changed the persisted analysis.");
        Require(await store.TryRebindPcmReferenceAsync(track,saved.TotalFrames,"lavpulse-new.pcm",default),
            "A matching PCM reference could not be rebound.");
        rawFuture["PcmFile"] = "lavpulse-new.pcm";
        Require(JsonNode.DeepEquals(rawFuture,JsonNode.Parse(await File.ReadAllTextAsync(manifest))) &&
            (await store.ReadPcmReferenceAsync(track,default)).PcmFile == "lavpulse-new.pcm" &&
            await store.ReadLastRunAsync(track,default) == saved.LastAnalysis,
            "Rebinding PCM rewrote unknown analysis data or the measured run.");

        // A structurally incompatible optional object can still leave a valid
        // typed core. Neither reading nor PCM reuse rewrites that raw object.
        rawFuture["MusicProfile"] = "future-encoding";
        await File.WriteAllTextAsync(manifest,rawFuture.ToJsonString());
        string incompatibleBytes = await File.ReadAllTextAsync(manifest);
        Require(await store.ReadAsync(track,default) is { MusicProfile: null, PcmFile: "lavpulse-new.pcm", Rhythm: not null } &&
            await File.ReadAllTextAsync(manifest) == incompatibleBytes,
            "An incompatible optional object invalidated the core cache or was overwritten.");

        var badPoints = JsonNode.Parse(committed)!.AsObject();
        badPoints["Points"] = "invalid";
        await File.WriteAllTextAsync(manifest, badPoints.ToJsonString());
        Require(await store.ReadAsync(track, default) is null &&
            (await store.ReadPcmReferenceAsync(track, default)).PcmFile == saved.PcmFile &&
            await store.ReadLastRunAsync(track, default) == saved.LastAnalysis,
            "The selective readers loaded the waveform when reading unrelated fields.");
        await File.WriteAllTextAsync(manifest, "{broken");
        Require(await store.ReadAsync(track, default) is null &&
            await store.ReadPcmReferenceAsync(track, default) == (7L, null) &&
            await store.ReadStorageDetailsAsync(track, default) is { Partial: true, ManifestBytes: 7, Parts.Length: 0 },
            "Malformed analysis exposed a PCM reference or lost manifest size.");

        await store.WriteAsync(track, saved, default);
        Directory.CreateDirectory(Path.Combine(root, "analysis-v12"));
        Directory.CreateDirectory(Path.Combine(root, "analysis-v14"));
        store.DeleteObsoleteVersions(default);
        Require(!Directory.Exists(Path.Combine(root, "analysis-v12")) &&
            Directory.Exists(Path.Combine(root, "analysis-v14")) && store.Exists(track),
            "Obsolete cleanup touched the active or a forward-version manifest.");

        store.Delete(alias);
        store.Delete(alias);
        Require(!store.Exists(track) && File.Exists(track.LocalPath), "Deleting analysis touched the original.");
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
