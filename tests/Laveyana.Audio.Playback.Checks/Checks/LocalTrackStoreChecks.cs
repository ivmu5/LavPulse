using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;
using Laveyana.Audio.Analysis.Scheduling;

internal static class LocalTrackStoreChecks
{
    public static async Task RunAsync(string directory)
    {
        Require(Type.GetType("Laveyana.Audio.Playback.TrackAnalysisRun, Laveyana.Audio.Playback") == typeof(TrackAnalysisRun) &&
            Type.GetType("Laveyana.Audio.Playback.TrackAnalysisTiming, Laveyana.Audio.Playback") == typeof(TrackAnalysisTiming),
            "Playback lost the public analysis measurement type forwards.");
        string root = Path.Combine(directory, "persistent-library");
        var store = new LocalTrackStore(root);
        var first = await store.CopyAsync(Source("first.mp3", 1), default);
        var second = await store.CopyAsync(Source("second.mp3", 2), default);
        var duplicate = await store.CopyAsync(Source("copy.mp3", 1), default);
        Require(first.LocalPath == duplicate.LocalPath, "Identical imports duplicated local media.");
        await CheckStreamedCopyAsync(store);
        await CheckImportComputeAsync(directory);
        await CheckTargetedPcmCleanupAsync(directory);
        await CheckStorageRecoveryAsync(directory);
        await CheckWaveStorageAsync(directory);
        await CheckStorageMigrationAsync(directory);
        long mediaBytes = new FileInfo(first.LocalPath!).Length;
        Require(await store.ReadTrackStorageSizeAsync(first, default) == mediaBytes,
            "A track without cached data did not report its MP3 size.");
        Require(await store.ReadTrackStorageSummaryAsync(first, default) == (mediaBytes, mediaBytes),
            "The storage card must use the same media length as the total without analysis.");
        var savedFolder = new[] { new StoredFolder("queue-snapshot", "Queue snapshot") };
        store.Remember(first, savedFolder);
        var capturedWrite = store.CaptureQueueWrite([second, first], first);
        store.ForgetAllLibraryMemberships(first);
        await capturedWrite();
        var captured = new LocalTrackStore(root);
        var restoredSnapshot = await captured.ReadQueueAsync(default, pcmLookahead: 0);
        Require(restoredSnapshot.Current?.LocalPath == first.LocalPath &&
            captured.LibrarySnapshot().Any(entry => entry.Folders.Any(folder => folder.Id == savedFolder[0].Id)) &&
            !store.LibrarySnapshot().Any(entry => entry.Folders.Any(folder => folder.Id == savedFolder[0].Id)),
            "The deferred queue write did not retain the state captured before the library edit.");
        await store.SaveQueueAsync(store.Snapshot([second, first], first));

        var preparation = new TrackPreparation(store.PcmDirectory);
        var scanned = await preparation.AnalyzeAsync(second.LocalPath!, default);
        await store.SaveAnalysisAsync(second, scanned.Waveform, scanned.Info, null, default);
        Require(!Directory.Exists(store.PcmDirectory), "Compact analysis allocated a PCM directory.");
        var ready = await preparation.ImportAsync(first, default);
        var measured = TrackAnalysisRunCapture.Capture(ready.Waveform, "Test", false, 123.45, "test-build");
        await store.SaveAnalysisAsync(first, ready.Waveform, ready.AudioInfo, ready.Path, default, run: measured);
        await store.SaveAnalysisAsync(first, scanned.Waveform, scanned.Info, null, default);

        foreach (string version in new[] { "analysis-v1", "analysis-v2", "analysis-v3", "analysis-v4", "analysis-v5", "analysis-v6", "analysis-v7", "analysis-v8", "analysis-v9", "analysis-v10", "analysis-v11", "analysis-v12" })
        {
            var path = Path.Combine(root, version);
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "legacy.json"), "{}");
        }
        var obsolete = Path.Combine(root, "analysis-v12");
        var reopened = new LocalTrackStore(root);
        var (tracks, current) = await reopened.ReadQueueAsync(default);
        Require(!Directory.Exists(obsolete) && !Directory.Exists(Path.Combine(root, "analysis-v1")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v2")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v3")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v4")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v5")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v6")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v7")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v8")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v9")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v10")) &&
            !Directory.Exists(Path.Combine(root, "analysis-v11")),
            "Old analysis manifests were not discarded on upgrade.");
        Require(tracks.Select(file => file.Name).SequenceEqual(["second.mp3", "first.mp3"]) &&
            ReferenceEquals(current, tracks[1]), "Queue order or current track changed after reopening.");
        Require(reopened.HasAnalysis(tracks[0]), "Compact analysis was not indexed after reopening.");
        var cached = await reopened.ReadAnalysisAsync(tracks[1], default);
        Require(cached is not null && cached.Rhythm is not null && reopened.FindPcm(cached) == ready.Path &&
            cached.MusicProfile is { HasCurrentDerived: true, LoudnessVersion: 1, LocalKeyVersion: TrackMusicProfile.CurrentLocalKeyVersion } &&
            cached.MusicProfile.IsValid(cached.TotalFrames),
            "Completed PCM was lost or replaced by a compact scan.");
        Require(await reopened.ReadTrackStorageSizeAsync(tracks[0], default) ==
                tracks[0].SizeBytes + AnalysisBytes(tracks[0]) &&
            await reopened.ReadTrackStorageSizeAsync(tracks[1], default) ==
                mediaBytes + AnalysisBytes(tracks[1]) + new FileInfo(ready.Path).Length,
            "Track storage did not include exactly the cache files that exist after reopening.");
        var foreign = tracks[1] with { LocalPath = Path.Combine(root, Path.GetFileName(tracks[1].LocalPath!)) };
        File.Copy(tracks[1].LocalPath!, foreign.LocalPath!);
        Require(await reopened.ReadAnalysisAsync(foreign, default) is null &&
            await reopened.ReadTrackStorageSizeAsync(foreign, default) == mediaBytes,
            "An external file with a canonical-looking name was associated with library analysis or PCM.");

        Require(cached!.LastAnalysis == measured && cached.ToWaveform().Timing == measured.Timing &&
            cached.LastAnalysis?.DecoderBackend == ready.Waveform.DecoderBackend,
            "Measured analysis metadata was not preserved after reopening.");
        var detailed = await reopened.ReadStorageReportAsync(tracks[1], default);
        Require(detailed.AudioBytes == mediaBytes && detailed.PcmBytes == new FileInfo(ready.Path).Length &&
            detailed.TotalBytes == await reopened.ReadTrackStorageSizeAsync(tracks[1], default) &&
            detailed.AnalysisParts.Sum(part => part.Bytes) == detailed.AnalysisBytes &&
            detailed.LastAnalysis == measured && detailed.BeatCount == cached.Rhythm!.BeatFrames.Length &&
            detailed.WaveformPoints == cached.Points.Length, "Storage breakdown or analysis statistics differ from saved files.");
        var slices = TrackStorageChart.Build(detailed);
        Require(slices.Sum(x => x.Bytes) == detailed.TotalBytes &&
            slices.Single(x => x.Name == "Анализ").Children.Sum(x => x.Bytes) == detailed.AnalysisBytes,
            "Chart counts shared bytes or double-counts analysis sections.");
        var chartArcs = TrackStorageChart.Arcs(slices);
        Require(chartArcs.Length > 0 && chartArcs[0].Start == 0 && chartArcs[^1].End == 1 &&
            chartArcs.Select((arc, i) => TrackStorageChart.Hit(chartArcs, (arc.Start + arc.End) / 2) == i).All(x => x) &&
            TrackStorageChart.Hit(chartArcs, 1) == 0, "Chart angle partition or hit testing failed.");
        var emptyChart = TrackStorageChart.Arcs(TrackStorageChart.Build(new(null, 0, 0, 0, [], 500, 300)));
        Require(emptyChart.Length == 0 && TrackStorageChart.Hit(emptyChart, 0) == -1, "Unknown audio or shared storage fabricated a slice.");
        await reopened.SaveAnalysisAsync(tracks[1], cached.ToWaveform(), cached.AudioInfo, ready.Path, default, reuseAnalysis: true);
        Require((await reopened.ReadAnalysisAsync(tracks[1], default))?.LastAnalysis == measured,
            "PCM reuse overwrote the original analysis measurement.");

        // Simulate a v13 manifest written before the optional music profile.
        // Reading it must reconstruct only derived features and keep PCM.
        string manifestPath = Path.Combine(root, "analysis-v13",
            Path.GetFileNameWithoutExtension(tracks[1].LocalPath) + ".json");
        string currentJson = await File.ReadAllTextAsync(manifestPath);
        var forward = System.Text.Json.Nodes.JsonNode.Parse(currentJson)!.AsObject();
        forward["MusicProfile"]!["EnergyVersion"] = int.MaxValue;
        forward["MusicProfile"]!["FutureFeature"] = "retain";
        await File.WriteAllTextAsync(manifestPath, forward.ToJsonString());
        var recovered = await reopened.ReadAnalysisAsync(tracks[1], default);
        Require(recovered?.MusicProfile is { HasCurrentDerived: true, LoudnessVersion: 1,
            LocalKeyVersion: TrackMusicProfile.CurrentLocalKeyVersion } &&
            recovered.LastAnalysis == measured, "A new energy revision lost independent analyses on read.");
        await reopened.SaveAnalysisAsync(tracks[1], recovered!.ToWaveform(), recovered.AudioInfo, ready.Path,
            default, reuseAnalysis: true);
        Require(System.Text.Json.Nodes.JsonNode.DeepEquals(forward,
            System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))),
            "Reusing saved analysis during PCM preparation downgraded a future feature.");
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(currentJson)!.AsObject();
        legacy.Remove("MusicProfile");
        legacy.Remove("LastAnalysis");
        await File.WriteAllTextAsync(manifestPath, legacy.ToJsonString());
        var migrated = await reopened.ReadAnalysisAsync(tracks[1], default);
        Require(migrated?.MusicProfile is { HasCurrentDerived:true, LoudnessVersion:0, LocalKeyVersion:0 } &&
            migrated.MusicProfile.Loudness is null && migrated.LastAnalysis is null && reopened.FindPcm(migrated)==ready.Path,
            "Legacy analysis was discarded or invented audio-derived features.");
        await File.WriteAllTextAsync(manifestPath,currentJson);

        var points = ready.Waveform.Points.ToArray();
        points[0] = points[0] with { Peak = 0.193f };
        var rescanned = new TrackWaveform(points, ready.Waveform.TotalFrames, ready.Waveform.FramesPerPoint)
        { MusicalKey = new TrackMusicalKey(9, MusicalMode.Minor, .7f, .85f, .18f, 12, 15) };
        var changes = new List<string>();
        reopened.TrackStorageChanged += _ => throw new IOException("observer failure");
        reopened.TrackStorageChanged += changes.Add;
        await reopened.SaveAnalysisAsync(tracks[1], rescanned, ready.AudioInfo, null, default, replaceAnalysis: true);
        cached = await reopened.ReadAnalysisAsync(tracks[1], default);
        Require(cached is not null && cached.Points[0] == points[0] && reopened.FindPcm(cached) == ready.Path &&
            cached.ToWaveform().MusicalKey == rescanned.MusicalKey &&
            ReferenceEquals(cached.ToWaveform().MusicProfile, cached.ToWaveform().MusicProfile),
            "Forced analysis did not replace the waveform while keeping compatible PCM.");

        // After PCM eviction the saved waveform remains usable when rebuilding the playback cache.
        await File.WriteAllBytesAsync(ready.Path, [1, 2]);
        Require(reopened.FindPcm(cached!) is null, "An incomplete cache was treated as playable.");
        Require(reopened.FindPcm(cached! with { TotalFrames = long.MaxValue }) is null &&
            reopened.FindPcm(cached! with { TotalFrames = 0 }) is null,
            "An invalid PCM frame count was accepted.");
        string outside = Path.Combine(root,"lavpulse-outside.pcm");
        await File.WriteAllBytesAsync(outside,[1,2,3]);
        try { reopened.EvictPcm(tracks[1],outside); throw new InvalidOperationException("External PCM deletion accepted."); }
        catch (ArgumentException) { }
        Require(File.Exists(outside),"Cache eviction deleted a file outside the cache.");
        Require(await reopened.ReadTrackStorageSizeAsync(tracks[1], default) == mediaBytes + AnalysisBytes(tracks[1]) + 2,
            "Track storage used estimated PCM size instead of its actual length.");
        reopened.EvictPcm(tracks[1], ready);
        Require(await reopened.ReadTrackStorageSizeAsync(tracks[1], default) == mediaBytes + AnalysisBytes(tracks[1]) &&
            changes.SequenceEqual([tracks[1].LocalPath, tracks[1].LocalPath]),
            "Cache changes did not update the media and analysis total or notify the library.");
        var waveform = cached!.ToWaveform();
        var rebuilt = await preparation.ImportAsync(tracks[1], null, (waveform, cached.AudioInfo), default);
        Require(ReferenceEquals(rebuilt.Waveform, waveform), "Rebuilding PCM recomputed a valid waveform.");
        rebuilt.Delete();

        await CheckScanOrderAsync(tracks);
        await CheckStartupPcmRetentionAsync(directory);
        await CheckFolderLibraryAsync(directory);
        await CheckLegacyQueueAsync(directory, first);
        CheckMetadataCache();
        Console.WriteLine("OK: durable track copies, queue restore, saved waveform reuse and ordered analysis.");
        Console.WriteLine("OK: track storage sizes, including analysis and PCM cache eviction.");

        long AnalysisBytes(TrackFile file) => new FileInfo(Path.Combine(root, "analysis-v13",
            Path.GetFileNameWithoutExtension(file.LocalPath) + ".json")).Length;
    }

    private static async Task CheckStorageRecoveryAsync(string directory)
    {
        string root = Path.Combine(directory,"storage-recovery");
        var store = new LocalTrackStore(root);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await store.CopyAsync(Source("cancelled.mp3",9),cancelled.Token); throw new InvalidOperationException("Cancelled import succeeded."); }
        catch (OperationCanceledException) { }
        Require(!Directory.Exists(root),"Cancelled import created storage.");
        var file = await store.CopyAsync(Source("recovery.mp3",9),default);
        byte[] expected = await File.ReadAllBytesAsync(file.LocalPath!);
        Require(file.SizeBytes == expected.Length,"Imported size was not published.");
        await File.WriteAllBytesAsync(file.LocalPath!,[0]);
        var repaired = await store.CopyAsync(Source("recovery.mp3",9),default);
        Require(repaired.LocalPath == file.LocalPath && (await File.ReadAllBytesAsync(file.LocalPath!)).SequenceEqual(expected),
            "Reimport did not repair a truncated media copy.");
        try { await store.ReadAnalysisAsync(file,cancelled.Token); throw new InvalidOperationException("Missing analysis ignored cancellation."); }
        catch (OperationCanceledException) { }
        Directory.CreateDirectory(store.PcmDirectory);
        string pcm = Path.Combine(store.PcmDirectory,"lavpulse-recovery.pcm");
        await File.WriteAllBytesAsync(pcm,[0,0,0,0]);
        await File.WriteAllTextAsync(Path.Combine(root,"queue.json"),"{broken");
        await store.ReadQueueAsync(default);
        Require(File.Exists(pcm),"Unreadable queue caused destructive PCM pruning.");
        await store.SaveQueueAsync(new([null!],null,[]));
        await store.ReadQueueAsync(default);
        Require(File.Exists(pcm),"Malformed queue entry caused destructive PCM pruning.");
        await store.SaveQueueAsync(new([new StoredTrack(new string('A',64),"missing.mp3")],null,[]));
        await store.ReadQueueAsync(default);
        Require(File.Exists(pcm),"Unavailable original caused destructive PCM pruning.");
        await store.SaveQueueAsync(new([],new string('B',64),[]));
        await store.ReadQueueAsync(default);
        Require(File.Exists(pcm),"Unresolved current track caused destructive PCM pruning.");
        await store.SaveQueueAsync(new([],null,[]));
        await store.ReadQueueAsync(default);
        Require(!File.Exists(pcm),"Valid empty queue did not release obsolete PCM.");
        var folders = new[] { new StoredFolder("original","Original") };
        Require(store.Remember(file,folders),"Could not remember recovery track.");
        folders[0] = new("changed","Changed");
        var snapshot = store.LibrarySnapshot();
        snapshot[0].Folders[0] = new("other","Other");
        Require(store.LibrarySnapshot()[0].Folders[0].Id == "original",
            "External array mutation corrupted the library membership.");
        var preparation=new TrackPreparation(store.PcmDirectory);
        var decoded=await preparation.ImportAsync(file,default);
        await store.SaveAnalysisAsync(file,decoded.Waveform,decoded.AudioInfo,decoded.Path,default);
        await store.ClearDerivedAsync(file,false,default);
        Require(File.Exists(file.LocalPath!)&&!File.Exists(decoded.Path)&&!store.HasAnalysis(file)&&
            await store.ReadAnalysisAsync(file,default) is null && store.LibrarySnapshot().Length==1,
            "Clearing analysis removed original/catalog or retained derived data.");
        await store.ClearDerivedAsync(file,true,default);
        Require(!File.Exists(file.LocalPath!)&&store.LibrarySnapshot().Length==0,
            "Deleting managed media retained the original or catalog membership.");
    }

    private static async Task CheckStorageMigrationAsync(string directory)
    {
        string root = Path.Combine(directory, "moving-library");
        string source = Path.Combine(root, "old", "library");
        string newBase = Path.Combine(root, "sd-volume");
        string target = LibraryStorageMigration.ResolveRoot(source, newBase);
        Directory.CreateDirectory(Path.Combine(source, "media"));
        Directory.CreateDirectory(Path.Combine(source, "analysis-v4"));
        Directory.CreateDirectory(Path.Combine(source, "pcm-v1"));
        await File.WriteAllBytesAsync(Path.Combine(source, "media", "one.mp3"), [1, 4, 9, 16]);
        await File.WriteAllTextAsync(Path.Combine(source, ".hidden-data"), "retain hidden library files");
        await File.WriteAllTextAsync(Path.Combine(source, "queue.json"), "{\"Tracks\":[]}");
        await File.WriteAllBytesAsync(Path.Combine(source, "analysis-v4", "one.json"), [4, 3, 2]);
        await File.WriteAllBytesAsync(Path.Combine(source, "pcm-v1", "one.pcm"), [7, 8, 9]);

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                await LibraryStorageMigration.MigrateAsync(source, target, cancelled.Token);
                throw new InvalidOperationException("A cancelled migration did not abort.");
            }
            catch (OperationCanceledException) { }
        }
        Require(Directory.Exists(source) && !Directory.Exists(target),
            "Cancelled relocation modified the original library.");

        // An interrupted transfer is resumable: preexisting incomplete files are overwritten.
        Directory.CreateDirectory(Path.Combine(target, "media"));
        await File.WriteAllBytesAsync(Path.Combine(target, "media", "one.mp3"), [0, 0]);
        await File.WriteAllTextAsync(Path.Combine(target, ".lavpulse-transfer-source"), source);
        await LibraryStorageMigration.MigrateAsync(source, target);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Require(File.Exists(copy), "Relocation lost a media, queue or cache file.");
            byte[] sourceBytes = await File.ReadAllBytesAsync(file);
            byte[] copiedBytes = await File.ReadAllBytesAsync(copy);
            Require(sourceBytes.AsSpan().SequenceEqual(copiedBytes),
                "Relocation corrupted media, queue or cache.");
        }
        Require(Directory.Exists(source) && File.Exists(Path.Combine(target, ".lavpulse-transfer-source")),
            "The source was deleted before the destination was committed.");
        LibraryStorageMigration.Confirm(target);
        Require(!File.Exists(Path.Combine(target, ".lavpulse-transfer-source")),
            "Verified migration marker was not cleared.");
        try
        {
            await LibraryStorageMigration.MigrateAsync(source, Path.Combine(source, "nested"));
            throw new InvalidOperationException("Recursive relocation was accepted.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("вложить")) { }
        Require(File.Exists(Path.Combine(source, "queue.json")), "Rejected relocation damaged the source.");
        Require(LibraryStorageMigration.PathsOverlap(source, Path.Combine(source, "nested")) &&
            LibraryStorageMigration.PathsOverlap(Path.Combine(source, "nested"), source) &&
            !LibraryStorageMigration.PathsOverlap(source, source + "-other"),
            "Path overlap protection rejected unrelated sibling paths or allowed nested paths.");

        string link = Path.Combine(source, "linked-directory");
        string external = Path.Combine(root, "outside-library");
        Directory.CreateDirectory(external);
        await File.WriteAllTextAsync(Path.Combine(external, "untouched.txt"), "external data");
        bool linkCreated = false;
        try
        {
            Directory.CreateSymbolicLink(link, external);
            linkCreated = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Windows may disallow symlink creation without Developer Mode.
        }
        if (linkCreated)
        {
            string rejected = Path.Combine(root, "rejected-transfer");
            bool refused = false;
            try { await LibraryStorageMigration.MigrateAsync(source, rejected); }
            catch (IOException) { refused = true; }
            finally { Directory.Delete(link); }
            Require(refused && !Directory.Exists(rejected) &&
                File.Exists(Path.Combine(external, "untouched.txt")),
                "Relocation silently skipped or traversed a redirected directory.");
        }
        Console.WriteLine("OK: restart-based, verified media/queue/analysis/PCM relocation and rollback.");
    }

    private static void CheckMetadataCache()
    {
        var cache = new TrackMetadataCache();
        var first = TrackFile.FromPath("first.mp3");
        var second = TrackFile.FromPath("second.mp3");
        var thumbnail = new TrackMetadata("Title", "Artist", new byte[3 * 1024 * 1024]);
        cache.Store(first, thumbnail);
        Require(ReferenceEquals(cache.Get(first), thumbnail), "A recycled row could not reuse its metadata.");
        cache.Store(second, thumbnail);
        Require(cache.Get(first) is null && ReferenceEquals(cache.Get(second), thumbnail),
            "The library metadata cache exceeded its artwork budget.");
        cache.Invalidate(new HashSet<string> { second.LocalPath! });
        Require(cache.Get(second) is null, "A rescan did not discard the cached thumbnail.");

        var textOnly = thumbnail with { Artwork = default };
        cache.Store(first, textOnly);
        for (int i = 0; i < 96; i++) cache.Store(TrackFile.FromPath($"track-{i}.mp3"), textOnly);
        Require(cache.Get(first) is null, "Track tags without artwork bypassed the cache's entry limit.");
        Console.WriteLine("OK: bounded library metadata reuse and rescan invalidation.");
    }

    private static async Task CheckFolderLibraryAsync(string directory)
    {
        string source = Path.Combine(directory, "source-folder");
        string child = Path.Combine(source, "Disc 2");
        Directory.CreateDirectory(child);
        await File.WriteAllBytesAsync(Path.Combine(source, "b.MP3"), [2, 2]);
        await File.WriteAllBytesAsync(Path.Combine(source, "a.mp3"), [1]);
        await File.WriteAllBytesAsync(Path.Combine(source, "notes.txt"), [0]);
        await File.WriteAllBytesAsync(Path.Combine(child, "c.mp3"), [3, 3, 3]);

        var folder = TrackFolderReader.FromDirectory(source, "Album", TrackFile.FromPath);
        var rootListing = await folder.ReadAsync(default);
        Require(rootListing.Children.Count == 1, "The browser did not expose a nested directory.");
        var folderSizes = await TrackFolderSizes.ReadAsync(folder, rootListing, default);
        Require(rootListing.Files.Select(file => file.SizeBytes).SequenceEqual([1L, 2L]) &&
            folderSizes[folder.Id] == 6 && folderSizes[rootListing.Children.Single().Id] == 3,
            "Folder totals did not include nested MP3 sizes or included another file type.");
        var storedSizes = await TrackFolderSizes.ReadAsync(folder, rootListing, default,
            (file, _) => ValueTask.FromResult(file.SizeBytes + 10));
        Require(storedSizes[folder.Id] == 36 && storedSizes[rootListing.Children.Single().Id] == 13,
            "Folder totals did not use the provided storage size.");
        var partial = TrackFolder.FromFiles(rootListing.Name, [rootListing.Files[0] with { SizeBytes = null }]) with
        {
            Children = rootListing.Children
        };
        var partialSizes = await TrackFolderSizes.ReadAsync(folder, partial, default);
        Require(partialSizes[folder.Id] is null && partialSizes[rootListing.Children.Single().Id] == 3,
            "Unknown sizes hid the size of a readable subfolder or produced an incomplete total.");
        var selectedSubfolder = await TrackFolderReader.ReadTracksAsync(rootListing.Children.Single(), default, [folder]);
        Require(selectedSubfolder.Select(item => item.File.Name).SequenceEqual(["c.mp3"]) &&
            selectedSubfolder[0].Folders.Select(item => item.Name).SequenceEqual(["Album", "Disc 2"]),
            "Selecting a subfolder included tracks outside its subtree or lost its ancestry.");
        var recursive = await TrackFolderReader.ReadTracksAsync(folder, default);
        Require(recursive.Select(item => item.File.Name).SequenceEqual(["a.mp3", "b.MP3", "c.mp3"]) &&
            recursive[^1].Folders.Select(item => item.Name).SequenceEqual(["Album", "Disc 2"]),
            "Recursive imports lost order or folder ancestry.");

        string libraryPath = Path.Combine(directory, "folder-library");
        var store = new LocalTrackStore(libraryPath);
        var queued = new List<TrackFile>();
        foreach (var item in recursive)
        {
            var local = await store.CopyAsync(item.File, default);
            Require(store.Remember(local, item.Folders) && !store.Remember(local, item.Folders),
                "Importing the same track into the same folder duplicated its membership.");
            queued.Add(local);
        }
        Require(store.Remember(queued[^1], [recursive[^1].Folders[^1]]),
            "The same media copy cannot be indexed from more than one folder path.");
        await store.SaveQueueAsync(store.Snapshot([queued[0]], queued[0]));
        Directory.Delete(source, recursive: true);

        var reopened = new LocalTrackStore(libraryPath);
        var restored = await reopened.ReadQueueAsync(default);
        Require(restored.Tracks.Length == 1, "Library-only tracks were returned to the playback queue.");
        await reopened.SaveQueueAsync(reopened.Snapshot([], null));
        var afterClear = new LocalTrackStore(libraryPath);
        var cleared = await afterClear.ReadQueueAsync(default);
        Require(cleared.Tracks.Length == 0 && cleared.Current is null &&
            afterClear.LibrarySnapshot().Length == queued.Count + 1 && queued.All(file => File.Exists(file.LocalPath)),
            "Clearing the saved queue lost library entries or restored removed rows.");
        var libraryRoot = reopened.OpenLibrary(reopened.LibrarySnapshot());
        var library = await libraryRoot.ReadAsync(default);
        Require(ReferenceEquals(library, await libraryRoot.ReadAsync(default)),
            "The same catalog snapshot rebuilt its sorted list of folders.");
        var albumFolder = library.Children.Single(folder => folder.Name == "Album");
        var album = await albumFolder.ReadAsync(default);
        Require(ReferenceEquals(album, await albumFolder.ReadAsync(default)),
            "Reopening a folder rebuilt its sorted tracks.");
        var nested = await album.Children.Single().ReadAsync(default);
        Require(nested.Files.Single().LocalPath == queued[^1].LocalPath &&
            album.Files.Select(file => file.Name).SequenceEqual(["a.mp3", "b.MP3"]),
            "The saved hierarchy failed to reopen after the source directory was deleted.");
        var savedSizes = await TrackFolderSizes.ReadAsync(libraryRoot, library, default);
        Require(nested.Files.Single().SizeBytes == 3 && savedSizes[libraryRoot.Id] == 9 &&
            savedSizes[albumFolder.Id] == 6 && savedSizes[album.Children.Single().Id] == 3,
            "Saved tracks and folder totals did not recover their file sizes after restart.");
        Require(library.Children.Single(folder => folder.Name == "Disc 2").Id != album.Children.Single().Id,
            "Different tree branches cannot share expansion state.");

        Require(reopened.ForgetLibraryItem("", null) == 0, "The library root could be removed by mistake.");
        Require(reopened.ForgetLibraryItem(albumFolder.Id, album.Files[0]) == 1 &&
            reopened.ForgetLibraryItem(albumFolder.Id, album.Files[0]) == 0,
            "Deleting a library track removed the wrong membership.");
        Require(reopened.ForgetLibraryItem(albumFolder.Id, null) == 2,
            "Deleting a library folder did not include the remaining tracks in its subtree.");
        await reopened.SaveQueueAsync(reopened.Snapshot(restored.Tracks, restored.Current));

        var afterDelete = new LocalTrackStore(libraryPath);
        var queue = await afterDelete.ReadQueueAsync(default);
        var remaining = await afterDelete.OpenLibrary(afterDelete.LibrarySnapshot()).ReadAsync(default);
        Require(queue.Tracks.Single().LocalPath == queued[0].LocalPath && File.Exists(queued[0].LocalPath) &&
            remaining.Children.Single().Name == "Disc 2",
            "Deleting a library branch removed a queued copy or another branch.");
    }

    private static async Task CheckLegacyQueueAsync(string directory, TrackFile source)
    {
        var store = new LocalTrackStore(Path.Combine(directory, "legacy-library"));
        var local = await store.CopyAsync(source, default);
        await store.SaveQueueAsync(new([new(Path.GetFileNameWithoutExtension(local.LocalPath!), local.Name)], null));
        await store.ReadQueueAsync(default);
        var listing = await store.OpenLibrary(store.LibrarySnapshot()).ReadAsync(default);
        Require(listing.Files.Single().Name == local.Name, "The legacy queue did not migrate into the local library.");
    }

    private static async Task CheckScanOrderAsync(TrackFile[] tracks)
    {
        TrackFile[] files = [.. tracks, TrackFile.FromPath("third.mp3"), TrackFile.FromPath("fourth.mp3")];
        var order = new List<string>();
        var prepared = new HashSet<TrackFile>();
        var analyzed = new HashSet<TrackFile>();
        Task Prepare(TrackFile file)
        {
            order.Add("pcm:" + file.Name);
            prepared.Add(file);
            analyzed.Add(file);
            return Task.CompletedTask;
        }
        Task Analyze(TrackFile file)
        {
            order.Add("scan:" + file.Name);
            analyzed.Add(file);
            return Task.CompletedTask;
        }

        var lookahead = new QueueTrackAnalysis(prepared.Contains, Prepare, () => { }, default, analyzed.Contains, Analyze);
        async Task ObserveLookaheadAsync(Task work)
        {
            await work;
            Require(lookahead.TryAcknowledgeCompletion(work), "Completed lookahead was not acknowledged.");
        }
        await ObserveLookaheadAsync(lookahead.Update(files, allowed: true, pcmLookahead: 1, analysisLookahead: 2)!);
        Require(order.SequenceEqual(["pcm:second.mp3", "scan:first.mp3"]) &&
            lookahead.Update(files, true, 1, 2) is null,
            "The worker exceeded its configured horizon or repeated completed analysis.");
        await ObserveLookaheadAsync(lookahead.Update(files, true, 2, 3)!);
        Require(order.SequenceEqual(["pcm:second.mp3", "scan:first.mp3", "pcm:first.mp3", "scan:third.mp3"]),
            "Changed horizons were not applied or PCM did not take precedence.");
        await ObserveLookaheadAsync(lookahead.Update(files[2..], true, 1, 0)!);
        Require(order.Last() == "pcm:third.mp3" && !analyzed.Contains(files[3]) &&
            lookahead.Update(files[2..], true, 1, 0) is null,
            "Disabling compact scan prevented necessary PCM or scanned beyond it.");
    }

    private static async Task CheckStartupPcmRetentionAsync(string directory)
    {
        var store = new LocalTrackStore(Path.Combine(directory, "retention"));
        var files = new List<TrackFile>();
        var caches = new List<CachedTrack>();
        var preparation = new TrackPreparation(store.PcmDirectory);
        for (int i = 0; i < 4; i++)
        {
            var file = await store.CopyAsync(Source($"retention-{i}.mp3", (byte)(20 + i)), default);
            var cache = await preparation.ImportAsync(file, default);
            await store.SaveAnalysisAsync(file, cache.Waveform, cache.AudioInfo, cache.Path, default);
            files.Add(file);
            caches.Add(cache);
        }
        await store.SaveQueueAsync(store.Snapshot(files, files[1]));
        await store.ReadQueueAsync(default, pcmLookahead: 1);
        Require(!File.Exists(caches[0].Path) && File.Exists(caches[1].Path) &&
            File.Exists(caches[2].Path) && !File.Exists(caches[3].Path),
            "Startup retained played or distant PCM, or deleted an occupied/preloaded track.");
        store.ClaimRestoredPcm(files[1]);
        // A queue edit before the retained next track is opened must release its
        // disk cache as well; it has no in-memory prepared entry yet.
        var removed = store.TakeUnclaimedPcm([files[1]]);
        Require(removed.Count == 1 && removed[0].Pcm == caches[2].Path,
            "Unclaimed startup PCM escaped the changed retention horizon.");
        foreach (var (file, pcm) in removed) store.EvictPcm(file, pcm);
        Require(!File.Exists(caches[2].Path) && File.Exists(caches[1].Path),
            "Unclaimed PCM cleanup removed the current deck or retained distant audio.");
        foreach (var file in files)
            Require(File.Exists(file.LocalPath) && await store.ReadAnalysisAsync(file, default) is { Rhythm: not null },
                "PCM eviction removed original audio or compact rhythm analysis.");
    }

    private static TrackFile Source(string name, byte marker) => new(name, async (output, token) =>
    {
        using var source = TrackPreparationChecks.CreateMp3();
        await source.CopyToAsync(output, token);
        output.WriteByte(marker);
    });

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task CheckTargetedPcmCleanupAsync(string directory)
    {
        string a = Path.Combine(directory, "a.pcm"), b = Path.Combine(directory, "b.pcm"),
            c = Path.Combine(directory, "c.pcm");
        var first = TrackFile.FromPath(Path.Combine(directory, "first.mp3"));
        var alias = TrackFile.FromPath(Path.Combine(directory, "alias.mp3"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleted = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var queue = new PcmCleanupQueue((_, path) =>
        {
            if (path == a)
            {
                entered.TrySetResult();
                release.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            }
            if (path == c)
            {
                secondEntered.TrySetResult();
                releaseSecond.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            }
            deleted.Add(path);
        });
        queue.Enqueue([(first, a), (first, c)]);
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            using var unrelated = queue.TryPin(b, out var unrelatedWait);
            Require(unrelated is not null && unrelatedWait is null,
                "Unrelated restore waited for global eviction.");
            using var same = queue.TryPin(a, out var sameWait);
            using var sameAlias = queue.TryPin(Path.Combine(directory, ".", "a.pcm"), out var aliasWait);
            Require(same is null && sameWait is not null && sameAlias is null &&
                ReferenceEquals(sameWait, aliasWait), "Alias did not observe the same pending PCM deletion.");
            queue.Enqueue([(alias, a), (alias, b)]);
            release.TrySetResult();
            await sameWait!.WaitAsync(timeout.Token);
            await secondEntered.Task.WaitAsync(timeout.Token);
            Require(!queue.DrainSnapshot().IsCompleted, "Per-file completion waited for the entire queue.");
            using var restored = queue.TryPin(a, out var restoredWait);
            Require(restored is not null && restoredWait is null, "Completed eviction remained registered.");
            unrelated!.Dispose();
            queue.Enqueue([(alias, b)]);
            releaseSecond.TrySetResult();
            await queue.DrainSnapshot().WaitAsync(timeout.Token);
            Require(deleted.SequenceEqual([a, c, b]), "PCM pin or duplicate eviction was not respected.");
        }
        finally
        {
            release.TrySetResult();
            releaseSecond.TrySetResult();
            await queue.DrainSnapshot().WaitAsync(timeout.Token);
        }

        // Failed deletion must complete its dependency and let a later retry through.
        int attempts = 0;
        var failing = new PcmCleanupQueue((_, _) =>
        {
            if (++attempts == 1) throw new IOException("Synthetic failure");
        });
        failing.Enqueue([(first, a)]);
        await failing.DrainSnapshot().WaitAsync(timeout.Token);
        using (var afterFailure = failing.TryPin(a, out var wait))
            Require(afterFailure is not null && wait is null, "Failed eviction leaked its pending dependency.");
        failing.Enqueue([(first, a)]);
        await failing.DrainSnapshot().WaitAsync(timeout.Token);
        Require(attempts == 2, "Failed eviction could not be retried.");
    }

    private static async Task CheckImportComputeAsync(string directory)
    {
        string root = Path.Combine(directory, "import-compute");
        var store = new LocalTrackStore(root);
        var slots = new TrackAnalysisSlots(1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        byte[] bytes = new byte[280_027];
        new Random(23).NextBytes(bytes);
        var copied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hashing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCopy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = new TrackFile("coordinated.mp3", async (destination, token) =>
        {
            copied.TrySetResult();
            await releaseCopy.Task.WaitAsync(token);
            await destination.WriteAsync(bytes, token);
        });
        using var firstScan = await slots.AcquireScanAsync(timeout.Token);
        var pending = store.CopyAsync(file, timeout.Token, token =>
        {
            var lease = slots.AcquireAuxiliaryAsync(token);
            hashing.TrySetResult();
            return lease;
        });
        try
        {
            await copied.Task.WaitAsync(timeout.Token);
            Require(!hashing.Task.IsCompleted && slots.UsageSnapshot().WaitingOrdinary == 0,
                "Import requested compute admission before copying the custom source.");
            releaseCopy.TrySetResult();
            await hashing.Task.WaitAsync(timeout.Token);
            Require(!pending.IsCompleted && slots.UsageSnapshot().WaitingOrdinary == 1,
                "Import hashing escaped the shared budget.");
            using (await slots.AcquirePreparationAsync(timeout.Token)) { }
            firstScan.Dispose();
            var saved = await pending.WaitAsync(timeout.Token);
            Require(Path.GetFileNameWithoutExtension(saved.LocalPath) ==
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) &&
                (await File.ReadAllBytesAsync(saved.LocalPath!, timeout.Token)).SequenceEqual(bytes) &&
                slots.UsageSnapshot().OrdinaryActive == 0, "Coordinated import changed the content ID or leaked admission.");
        }
        finally
        {
            releaseCopy.TrySetResult();
            firstScan.Dispose();
            try { await pending.WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }

        var streamed = TrackFile.FromStream("streamed.mp3", () => Task.FromResult<Stream>(new MemoryStream(bytes)));
        using var secondScan = await slots.AcquireScanAsync(timeout.Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = store.CopyAsync(streamed, cancel.Token, token =>
        {
            var lease = slots.AcquireAuxiliaryAsync(token);
            requested.TrySetResult();
            return lease;
        });
        try
        {
            await requested.Task.WaitAsync(timeout.Token);
            cancel.Cancel();
            try { await blocked; throw new InvalidOperationException("Cancelled import hashing completed."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Require(slots.UsageSnapshot().WaitingOrdinary == 0 &&
                !Directory.EnumerateFiles(store.MediaFolder, "*.tmp").Any(),
                "Cancelled import retained a temporary copy or pending admission.");
        }
        finally
        {
            cancel.Cancel();
            secondScan.Dispose();
            try { await blocked; }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        var streamedSaved = await store.CopyAsync(streamed, timeout.Token, token => slots.AcquireAuxiliaryAsync(token));
        Require(Path.GetFileNameWithoutExtension(streamedSaved.LocalPath) ==
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) &&
            slots.UsageSnapshot().OrdinaryActive == 0, "Streamed import changed identity or retained compute admission.");
    }

    private static async Task CheckStreamedCopyAsync(LocalTrackStore store)
    {
        var bytes = new byte[280_027];
        new Random(19).NextBytes(bytes);
        var streamed = TrackFile.FromStream("streamed.mp3", () => Task.FromResult<Stream>(new MemoryStream(bytes)));
        var saved = await store.CopyAsync(streamed, default);
        string expectedId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        Require(Path.GetFileNameWithoutExtension(saved.LocalPath) == expectedId &&
            (await File.ReadAllBytesAsync(saved.LocalPath!)).SequenceEqual(bytes),
            "Hashing while importing changed the media bytes or durable content ID.");

        var custom = streamed with
        {
            CopyToAsync = async (destination, token) =>
            {
                await destination.WriteAsync(bytes, token);
                destination.Position = 0;
                await destination.WriteAsync(new byte[] { (byte)~bytes[0] }, token);
            }
        };
        var customized = await store.CopyAsync(custom, default);
        bytes[0] = (byte)~bytes[0];
        Require(customized.LocalPath != saved.LocalPath &&
            (await File.ReadAllBytesAsync(customized.LocalPath!)).SequenceEqual(bytes),
            "A custom seekable import was replaced by its original stream factory.");
        File.Delete(saved.LocalPath!);
        File.Delete(customized.LocalPath!);
    }
    private static async Task CheckWaveStorageAsync(string directory)
    {
        var store = new LocalTrackStore(Path.Combine(directory, "wave-library"));
        var file = TrackFile.FromStream("test.WAV", () => Task.FromResult<Stream>(TrackPreparationChecks.CreateWave()));
        var local = await store.CopyAsync(file, default);
        Require(Path.GetExtension(local.LocalPath) == ".wav", "WAV extension was not preserved.");
        await store.SaveQueueAsync(store.Snapshot([local], local));
        var reopened = new LocalTrackStore(Path.Combine(directory, "wave-library"));
        var restored = await reopened.ReadQueueAsync(default);
        Require(restored.Tracks.Single().LocalPath == local.LocalPath &&
            reopened.ReportAudioPath(Path.GetFileNameWithoutExtension(local.LocalPath!)) == local.LocalPath,
            "WAV library restoration failed.");
    }
}
