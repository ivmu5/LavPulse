using System.Reflection;
using System.Text.Json.Serialization;
using Laveyana.Audio;
using Laveyana.Audio.Analysis.Encoded;
using Laveyana.Audio.Decoding;
using Laveyana.Audio.Playback;

internal static class ModuleCompatibilityChecks
{
    // Reviewed against the explicit forwarding declarations in Playback.
    // A changed owner or forwarding set is an intentional compatibility
    // decision and must update this manifest alongside the migration.
    private static readonly (string Owner, string[] Types)[] PlaybackForwards =
    [
        ("Laveyana.Audio.Analysis.Pipeline",
            ["TrackWaveform", "TrackRhythmAnalyzer", "TrackMusicProfileAnalyzer", "MixCompatibilityAnalyzer"]),
        ("Laveyana.Audio.Analysis.Rhythm",
            ["TrackBeatGrid", "TrackTempoSection", "TrackTempoWindow", "TrackOnsetDiagnostic", "TrackBeatEstimate", "TrackRhythmHypothesis"]),
        ("Laveyana.Audio.Analysis.Waveform", ["WaveformPoint"]),
        ("Laveyana.Audio.Analysis.Tonality", ["MusicalMode", "TrackMusicalKey", "TrackKeySection"]),
        ("Laveyana.Audio.Analysis.Loudness", ["TrackLoudness", "LoudnessPoint"]),
        ("Laveyana.Audio.Analysis.MusicProfile",
            ["TrackEnergyPoint", "MusicSectionKind", "TrackMusicSection", "TrackMeterSection", "TrackMusicProfile", "MixCompatibility"]),
        ("Laveyana.Audio.Analysis.Diagnostics", ["TrackAnalysisRun", "TrackAnalysisTiming"]),
        ("Laveyana.Audio.Metadata", ["TrackMetadata", "TrackAudioInfo", "TrackChannelMode"]),
        ("Laveyana.Audio.Catalog",
            ["TrackFile", "TrackFolder", "TrackFolderSource", "ArtistCreditDraft", "RecordingVersionDraft",
             "TrackCatalogDraft", "CatalogArtist", "CatalogCredit", "CatalogVersion", "CatalogRecording",
             "TrackCatalogSnapshot", "TrackParentOption", "TrackEditorRequest", "CatalogTreeNode",
             "TrackCatalogText", "ArtistProfileRecording", "ArtistProfile", "TrackDisplayMetadata", "TrackImportMetadataProposal"]),
        ("Laveyana.Audio.Processing.Equalizer", ["EqualizerSettings"]),
        ("Laveyana.Audio", ["Pcm16"])
    ];

    internal static void Run()
    {
        CheckForwards(typeof(TrackPreparation).Assembly, PlaybackForwards);
        CheckForwards(typeof(AudioDecoder).Assembly, [("Laveyana.Audio", ["Pcm16"])]);

        // These are the public source/binary boundaries touched by 16A/B.
        CheckConstructor(typeof(TrackPreparation), [typeof(string)]);
        CheckConstructor(typeof(EncodedTrackAnalyzer), [typeof(string)]);
        CheckConstructor(typeof(TrackWaveform), [typeof(IReadOnlyList<WaveformPoint>), typeof(long), typeof(int)]);

        CheckMethod(typeof(TrackPreparation), "ReadMetadataAsync", typeof(Task<TrackMetadata>),
            false, [typeof(TrackFile), typeof(CancellationToken)]);
        CheckMethod(typeof(TrackPreparation), "ImportAsync", typeof(Task<CachedTrack>),
            false, [typeof(TrackFile), typeof(CancellationToken)]);
        CheckMethod(typeof(TrackPreparation), "ImportAsync", typeof(Task<CachedTrack>),
            false, [typeof(TrackFile), typeof(TrackMetadata), typeof(CancellationToken)]);
        CheckMethod(typeof(TrackWaveform), "Analyze", typeof(TrackWaveform),
            true, [typeof(IPcmSource), typeof(CancellationToken)]);
        CheckMethod(typeof(TrackWaveform), "Analyze", typeof(TrackWaveform),
            true, [typeof(IPcmSource), typeof(CancellationToken), typeof(bool)]);

        CheckMethod(typeof(EncodedTrackAnalyzer), "ReadMetadataAsync", typeof(Task<TrackMetadata>),
            false, [typeof(TrackFile), typeof(CancellationToken)]);
        var encoded = CheckMethod(typeof(EncodedTrackAnalyzer), "AnalyzeAsync",
            typeof(Task<(TrackWaveform, TrackAudioInfo)>), false,
            [typeof(TrackFile), typeof(CancellationToken), typeof(bool)]);
        var parameters = encoded.GetParameters();
        Require(parameters[1].IsOptional && parameters[2].IsOptional &&
            parameters[2].DefaultValue is false, "The standalone analyzer's optional parameters changed.");

        CheckProperty(typeof(TrackWaveform), "Points", typeof(IReadOnlyList<WaveformPoint>));
        CheckProperty(typeof(TrackWaveform), "TotalFrames", typeof(long));
        CheckProperty(typeof(TrackWaveform), "FramesPerPoint", typeof(int));
        CheckProperty(typeof(TrackWaveform), "Rhythm", typeof(TrackBeatGrid));
        CheckProperty(typeof(TrackWaveform), "MusicalKey", typeof(TrackMusicalKey));
        CheckProperty(typeof(TrackWaveform), "MusicProfile", typeof(TrackMusicProfile));
        Require(CheckProperty(typeof(TrackWaveform), "Timing", typeof(TrackAnalysisTiming))
            .GetCustomAttribute<JsonIgnoreAttribute>() is not null &&
            CheckProperty(typeof(TrackWaveform), "DecoderBackend", typeof(string))
            .GetCustomAttribute<JsonIgnoreAttribute>() is not null,
            "Transient timing or backend entered the persisted waveform contract.");

        Console.WriteLine("OK: exact module type-forward owners, legacy preparation and waveform API.");
    }

    private static void CheckForwards(Assembly assembly, (string Owner, string[] Types)[] groups)
    {
        const string prefix = "Laveyana.Audio.Playback.";
        var expected = groups.SelectMany(group => group.Types.Select(name => (Name: prefix + name, Owner: group.Owner)))
            .ToDictionary(item => item.Name, item => item.Owner, StringComparer.Ordinal);
        // GetForwardedTypes can include nested types implicitly; the reviewed
        // manifest covers the explicit non-nested TypeForwardedTo declarations.
        var actual = assembly.GetForwardedTypes().Where(type => !type.IsNested)
            .ToDictionary(type => type.FullName!, type => type.Assembly.GetName().Name!, StringComparer.Ordinal);
        Require(actual.Count == expected.Count &&
            expected.All(pair => actual.TryGetValue(pair.Key, out var owner) && owner == pair.Value),
            $"{assembly.GetName().Name}: forwarded names or destination assemblies changed. " +
            string.Join("; ", expected.Where(pair => !actual.TryGetValue(pair.Key, out var owner) || owner != pair.Value)
                .Select(pair => $"{pair.Key}: expected {pair.Value}, actual {actual.GetValueOrDefault(pair.Key) ?? "missing"}")
                .Concat(actual.Keys.Except(expected.Keys).Select(name => $"unexpected {name}"))));
    }

    private static void CheckConstructor(Type owner, Type[] parameters) =>
        Require(owner.GetConstructor(parameters) is not null, $"{owner.FullName}: public constructor removed.");

    private static MethodInfo CheckMethod(Type owner, string name, Type result, bool isStatic, Type[] parameters)
    {
        var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var method = owner.GetMethod(name, flags, binder: null, types: parameters, modifiers: null);
        Require(method is not null && method.ReturnType == result, $"{owner.FullName}.{name}: public signature changed.");
        return method!;
    }

    private static PropertyInfo CheckProperty(Type owner, string name, Type type)
    {
        var property = owner.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        Require(property is not null && property.PropertyType == type && property.GetMethod?.IsPublic == true,
            $"{owner.FullName}.{name}: public property changed.");
        return property!;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
