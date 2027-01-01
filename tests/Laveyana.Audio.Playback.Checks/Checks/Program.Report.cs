using System.IO.Compression;
using Laveyana.LavPulse.Tracks;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Analysis.Diagnostics;
using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.LavPulse.Controls;
using System.Text.Json;

internal static partial class Program
{
    private static void CheckAnalysisFeedbackWheel()
    {
        var rounding = new AnalysisFeedbackWheel.Layout(120, 80, 117, -.9833333333333333, 121 / 720d);
        Require(rounding.Start + rounding.Span - rounding.Span < rounding.Start,
            "The original Android clamp regression input no longer exercises rounding.");
        var firstChild = AnalysisFeedbackWheel.Child(rounding, 0, 6, 0, 4, .5);
        var lastChild = AnalysisFeedbackWheel.Child(rounding, 0, 6, 3, 4, .5);
        var firstChildCenter = SectorPoint(firstChild, .5, .5);
        Require(firstChild.Start >= rounding.Start && lastChild.End <= rounding.Start + rounding.Span &&
            firstChild.Contains(firstChildCenter.X, firstChildCenter.Y),
            "A child fan that uses the entire available arc escaped its parent or lost its hit area.");
        CheckGeneratedFeedbackGeometry();

        using var ring = RingSectorPath.Build(100, 100, 22, 87, -.36, .44, samplesPerTurn: 144, minimum: 3);
        const int steps = 116;
        Require(ring.Closed && ring.Count == 2 * (steps + 1), "Ring sector changed its point count or winding.");
        for (int i = 0; i <= steps; i++)
        {
            double angle = (-.36 + .8 * i / steps) * Math.Tau;
            var outer = ring[i];
            var inner = ring[ring.Count - 1 - i];
            Require(Math.Abs(outer.X - (100 + 87 * (float)Math.Sin(angle))) < .0001f &&
                Math.Abs(inner.Y - (100 - 22 * (float)Math.Cos(angle))) < .0001f,
                "The shared sector changed the screen-space outline.");
        }
        using var cache = new RingSectorCache(2);
        var bounds = new RingSectorGeometry(10, 10, 3, 10, .1, .2);
        var stable = cache.Get(0, bounds);
        Require(ReferenceEquals(stable, cache.Get(0, bounds)) &&
            !ReferenceEquals(stable, cache.Get(1, bounds)) &&
            !ReferenceEquals(stable, cache.Get(0, bounds with { Outer = 11 })),
            "The radial cache did not preserve stable paths or update the changed slot.");
        int count = AnalysisFeedbackReasons.All.Count;
        var full = AnalysisFeedbackWheel.Fit(600, 400, 200, 200);
        Require(full.X == 200 && full.Y == 200 && full.Span == 1 && full.Radius == 117,
            "Compact wheel lost its trigger center or preferred radius.");
        Require(AnalysisFeedbackWheel.WrapWords("Сдвиг фазы", 2, 5, word => word.Length) is { } wrapped &&
            wrapped.SequenceEqual(new[] { "Сдвиг", "фазы" }), "Radial labels split words or failed to wrap.");
        Require(AnalysisFeedbackWheel.WrapWords("Длинноеслово", 2, 5, word => word.Length) is null &&
            AnalysisFeedbackWheel.WrapWords("Нет сетки", 1, 5, word => word.Length) is null,
            "An oversized radial word must use a fallback, not a smaller font or broken word.");
        Require(AnalysisFeedbackWheel.WrapWords("Нет сетки", 2, 9, word => word.Length) is { Length: 1 },
            "A label that fits was wrapped unnecessarily.");
        Require(AnalysisFeedbackWheel.IsCenter(full, full.X, full.Y) &&
            !AnalysisFeedbackWheel.IsCenter(full, full.X + full.Inner, full.Y) &&
            !AnalysisFeedbackWheel.IsCenter(default, 0, 0), "Cancellation center must be inside the transparent hole only.");
        var above = AnalysisFeedbackWheel.PlaceHeader(full, 600, 400);
        Require(above.IsVisible && above.Y + above.Height < full.Y - full.Radius, "Heading did not prefer the top.");
        var rightLayout = AnalysisFeedbackWheel.Fit(600, 250, 200, 125);
        var right = AnalysisFeedbackWheel.PlaceHeader(rightLayout, 600, 250);
        Require(right.IsVisible && right.X > rightLayout.X + rightLayout.Radius, "Heading did not fall back to the right.");
        var leftLayout = AnalysisFeedbackWheel.Fit(600, 250, 400, 125);
        var left = AnalysisFeedbackWheel.PlaceHeader(leftLayout, 600, 250);
        Require(left.IsVisible && left.X + left.Width < leftLayout.X - leftLayout.Radius, "Heading did not fall back to the left.");
        var bottomLayout = AnalysisFeedbackWheel.Fit(270, 400, 135, 125);
        var bottom = AnalysisFeedbackWheel.PlaceHeader(bottomLayout, 270, 400);
        Require(bottom.IsVisible && bottom.Y > bottomLayout.Y + bottomLayout.Radius, "Heading did not fall back to the bottom.");
        var cramped = AnalysisFeedbackWheel.FitWithHeader(320, 240, 160, 120);
        var crampedHeader = AnalysisFeedbackWheel.PlaceHeader(cramped, 320, 240);
        Require(cramped.X == 160 && cramped.Y == 120 && crampedHeader.IsVisible &&
            crampedHeader.X >= 0 && crampedHeader.Y >= 0 &&
            crampedHeader.X + crampedHeader.Width <= 320 && crampedHeader.Y + crampedHeader.Height <= 240,
            "Compact heading lost the trigger center or escaped the viewport.");
        var reduced = AnalysisFeedbackWheel.Fit(600, 400, 102, 200);
        Require(reduced.X == 102 && reduced.Span == 1 && reduced.Radius < full.Radius,
            "Wheel did not shrink before falling back to an inward fan.");
        var edge = AnalysisFeedbackWheel.Fit(600, 400, 24, 200);
        Require(edge.X == 24 && edge.Y == 200 && edge.Span > 0 && edge.Span < 1,
            "Edge layout shifted the button center or failed to choose an inward fan.");
        foreach (var layout in new[] { full, reduced, edge, AnalysisFeedbackWheel.Fit(320, 240, 24, 24) })
        {
            for (int i = 0; i < count; i++)
            {
                var main = AnalysisFeedbackWheel.MainSector(layout, i, count, 0);
                var expanded = AnalysisFeedbackWheel.MainSector(layout, i, count, 1);
                double turn = (main.Start + main.End) / 2 * Math.Tau;
                double r = (main.Inner + main.Outer) / 2;
                Require(main.Contains(main.X + Math.Sin(turn) * r, main.Y - Math.Cos(turn) * r) &&
                    !main.Contains(layout.X, layout.Y) && expanded.Outer > main.Outer,
                    "Main sector does not match the visible ring, transparent center, or hover expansion.");
                double gap = layout.Start + i * layout.Span / count;
                Require(!main.Contains(main.X + Math.Sin(gap * Math.Tau) * r, main.Y - Math.Cos(gap * Math.Tau) * r),
                    "A visible angular gap accepted a selection.");
                int details = AnalysisFeedbackReasons.All[i].Negative.Length + 1;
                for (int j = 0; j < details; j++)
                {
                    var child = AnalysisFeedbackWheel.Child(layout, i, count, j, details, 1);
                    double a = (child.Start + child.End) / 2 * Math.Tau;
                    double radius = (child.Inner + child.Outer) / 2;
                    Require(child.Inner > expanded.Outer &&
                        child.Contains(child.X + Math.Sin(a) * radius, child.Y - Math.Cos(a) * radius),
                        "Expanded child geometry overlaps its parent or cannot be selected.");
                }
            }
        }
        Require(AnalysisFeedbackWheel.Hit(0, count) == 0 &&
            AnalysisFeedbackWheel.Hit(1, count) == 0 &&
            AnalysisFeedbackWheel.Hit(-.001, count) == count - 1 &&
            AnalysisFeedbackWheel.Hit(double.NaN, count) == -1 &&
            AnalysisFeedbackWheel.Hit(0, 0) == -1, "Feedback wheel wraparound is inconsistent.");
        for (int i = 0; i < count; i++)
        {
            double mid = (i + .5) / count;
            Require(AnalysisFeedbackWheel.Hit(mid, count) == i, "Reason sectors are not equal.");
            var reason = AnalysisFeedbackReasons.All[i];
            foreach (bool positive in new[] { true, false })
            {
                var details = (positive ? reason.Positive : reason.Negative).Cast<string?>().Prepend(null).ToArray();
                var fan = AnalysisFeedbackWheel.DetailFan(i, count, details.Length);
                Require(Math.Abs(fan.Start + fan.Span / 2 - mid) < 1e-10,
                    "Subreason fan is not centered on the selected category.");
                for (int j = 0; j < details.Length; j++)
                {
                    double turn = fan.Start + fan.Span * (j + .5) / details.Length;
                    Require(AnalysisFeedbackWheel.Hit(turn, details.Length, fan.Start, fan.Span) == j &&
                        AnalysisFeedbackWheel.Hit(turn + 1, details.Length, fan.Start, fan.Span) == j &&
                        AnalysisFeedbackReasons.IsValid(positive, reason.Id, details[j]),
                        "A visible subreason does not resolve to the original diagnostic taxonomy.");
                }
                if (fan.Span < 1)
                    Require(AnalysisFeedbackWheel.Hit(fan.Start + fan.Span + (1 - fan.Span) / 2,
                        details.Length, fan.Start, fan.Span) == -1, "Empty outer ring committed feedback.");
            }
        }
    }

    private static async Task CheckTrackReportBundleAsync(string directory)
    {
        string root = Path.Combine(directory, "report-check");
        Directory.CreateDirectory(root);
        await CheckAdaptiveProposalPersistenceAsync(root);
        string id = new string('A', 64);
        string mp3 = Path.Combine(root, id + ".mp3");
        byte[] original = Enumerable.Range(0, 8192).Select(n => (byte)(n % 251)).ToArray();
        await File.WriteAllBytesAsync(mp3, original);
        string storage = Path.Combine(root, "reports.json");
        var reports = new TrackReportStore(storage);
        bool first = await reports.RegisterAsync(id, "Original.mp3", "Tempo Mix", "DJ",
            "LAVPULSE TRACK DIAGNOSTICS v5", default);
        bool registeredAgain = await reports.RegisterAsync(id, "Original.mp3", "Tempo Mix", "DJ",
            "LAVPULSE TRACK DIAGNOSTICS v6", default);
        Require(first && !registeredAgain, "Opening the manual BPM editor created duplicate track reports.");
        var registered = await new TrackReportStore(storage).ReadAllAsync(default);
        Require(registered.Length == 1 && registered[0].Marks.Count == 0 &&
                registered[0].Analysis.EndsWith("v6"),
            "A manually enrolled track disappeared after restarting before a section was saved.");

        // Ratings are independent of manual beat taps and preserve their historical grid.
        var feedback = new TrackAnalysisFeedback(false, "tempo", "half", 24000, DateTimeOffset.UtcNow, false, "test", "historical-grid");
        var snapshot = new AnalysisFeedbackSnapshot("historical-grid", "historical analysis", [0L, 24000L], [0L, 24000L], 120, .8f, 96000, false);
        await reports.AddFeedbackAsync(id, "Original.mp3", "Tempo Mix", "DJ", feedback, snapshot, default);
        await reports.AddFeedbackAsync(id, "Original.mp3", "Tempo Mix", "DJ",
            feedback with { Positive = true, Reason = "grid", Detail = "aligned" }, snapshot, default);
        var withFeedback = await new TrackReportStore(storage).ReadAllAsync(default);
        Require(withFeedback[0].Feedback.Length == 2 && withFeedback[0].Feedback[0] == feedback &&
            withFeedback[0].FeedbackSnapshots.Length == 1 &&
            withFeedback[0].FeedbackSnapshots[0].BeatFrames.SequenceEqual(snapshot.BeatFrames) &&
            withFeedback[0].Marks.Count == 0, "Analysis ratings were lost, duplicated their snapshots, or altered manual comments.");
        try
        {
            await reports.AddFeedbackAsync(id, "Original.mp3", "Tempo Mix", "DJ",
                feedback with { Detail = "aligned" }, snapshot, default);
            throw new InvalidOperationException("Invalid rating taxonomy accepted.");
        }
        catch (ArgumentException) { }
        string ratingsZip = Path.Combine(root, "ratings-only.zip");
        await TrackReportArchive.CreateAsync(withFeedback, ratingsZip, key => Path.Combine(root, key + ".mp3"),
            default, includeAudio: false, annotationsOnly: true);
        using (var ratingArchive = ZipFile.OpenRead(ratingsZip))
        {
            var entry = ratingArchive.Entries.Single(e => e.FullName.EndsWith("/annotations.json"));
            using var input = entry.Open();
            var restoredFeedback = await JsonSerializer.DeserializeAsync(input, TrackReportJson.Default.ListTrackIssueReport);
            Require(restoredFeedback?[0].Feedback.Length == 2 &&
                restoredFeedback[0].FeedbackSnapshots.Length == 1 &&
                ratingArchive.Entries.Count == 6 &&
                ratingArchive.Entries.Any(e => e.FullName.EndsWith("/analysis-feedback.txt")),
                "Annotations-only export omitted analysis ratings.");
        }

        // Export must not hold its packing lane when invoking a nested analysis.
        var exportSlots = new TrackAnalysisSlots(1);
        using (var exportTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            int analyses = 0;
            string coordinated = Path.Combine(root, "coordinated.zip");
            int errors = await TrackReportArchive.CreateAsync(registered, coordinated, _ => mp3, exportTimeout.Token,
                analyze: async (_, token) =>
                {
                    Require(exportSlots.UsageSnapshot().OrdinaryActive == 0,
                        "Export held a compute lease across fresh analysis.");
                    using var lease = await exportSlots.AcquireScanAsync(token);
                    analyses++;
                    throw new IOException("Synthetic diagnostic failure");
                }, acquireCompute: token => exportSlots.AcquireAuxiliaryAsync(token));
            Require(analyses == 1 && errors == 1 && File.Exists(coordinated) &&
                exportSlots.UsageSnapshot().OrdinaryActive == 0,
                "Coordinated export lost its fallback archive or leaked a compute slot.");

            using var scan = await exportSlots.AcquireScanAsync(exportTimeout.Token);
            using var cancelPacking = CancellationTokenSource.CreateLinkedTokenSource(exportTimeout.Token);
            var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string cancelledPath = Path.Combine(root, "cancelled-packing.zip");
            var pendingExport = TrackReportArchive.CreateAsync(registered, cancelledPath, _ => mp3,
                cancelPacking.Token, annotationsOnly: true, acquireCompute: token =>
                {
                    var lease = exportSlots.AcquireAuxiliaryAsync(token);
                    requested.TrySetResult();
                    return lease;
                });
            try
            {
                await requested.Task.WaitAsync(exportTimeout.Token);
                Require(!pendingExport.IsCompleted, "Packing ignored occupied compute capacity.");
                cancelPacking.Cancel();
                try { await pendingExport; throw new InvalidOperationException("Cancelled packing succeeded."); }
                catch (OperationCanceledException) when (cancelPacking.IsCancellationRequested) { }
                Require(!File.Exists(cancelledPath) &&
                    !Directory.EnumerateFiles(root, "cancelled-packing.zip.*.tmp").Any() &&
                    exportSlots.UsageSnapshot().WaitingOrdinary == 0,
                    "Cancelled packing retained a temporary archive or waiter.");
            }
            finally
            {
                cancelPacking.Cancel();
                scan.Dispose();
                try { await pendingExport; }
                catch (OperationCanceledException) when (cancelPacking.IsCancellationRequested) { }
            }
        }

        string zipBeforeMarks = Path.Combine(root, "empty-marks.zip");
        await TrackReportArchive.CreateAsync(registered, zipBeforeMarks, key => Path.Combine(root, key + ".mp3"),
            default, includeAudio: true);
        using (var archive = ZipFile.OpenRead(zipBeforeMarks))
        {
            using var copy = archive.Entries.Single(e => e.Name == "Original.mp3").Open();
            using var memory = new MemoryStream();
            await copy.CopyToAsync(memory);
            Require(memory.ToArray().SequenceEqual(original),
                "A track enrolled without saved BPM ranges lost its original MP3 in ZIP export.");
        }

        var section = new TrackIssueMark(5L * Rate, 24L * Rate, "steady kick",
            DateTimeOffset.UtcNow, TrackReportMarkKind.StrongRhythm, 250, 3, 148.5);
        await reports.AddAsync(id, "Original.mp3", "Tempo Mix", "DJ", "analysis", section, default);
        var issue = new TrackIssueMark(10L * Rate, 11L * Rate, "BeatGrid offset",
            DateTimeOffset.UtcNow);
        await reports.AddAsync(id, "Original.mp3", "Tempo Mix", "DJ", "analysis", issue, default);
        var updated = await new TrackReportStore(storage).ReadAllAsync(default);
        Require(updated.Length == 1 && updated[0].Marks.Count == 2 &&
            updated[0].Marks[0].SuggestedBpm == 148.5 &&
            updated[0].Marks[0].PossibleMissingBeats == 3,
            "Multiple hand-defined tempo sections were duplicated or lost on disk.");
        string copyText = TrackReportArchive.RenderText(updated);
        Require(copyText.Contains("user BPM≈148.5") &&
            copyText.Contains("up to 3 missing beats") && copyText.Contains("BeatGrid offset"),
            "Diagnostic report omitted human timing uncertainty or user-supplied BPM.");
        string bundle = Path.Combine(root, "full-report.zip");
        await TrackReportArchive.CreateAsync(updated, bundle, key => Path.Combine(root, key + ".mp3"), default, includeAudio: true);
        using (var archive = ZipFile.OpenRead(bundle))
        {
            Require(archive.Entries.Any(e => e.FullName == "full-report.txt") &&
                archive.Entries.Any(e => e.FullName.EndsWith("/analysis.txt")) &&
                archive.Entries.Any(e => e.FullName.EndsWith("/comments.txt")),
                "ZIP is missing diagnostic analysis or manual comments.");
            using var originalEntry = archive.Entries.Single(e => e.Name == "Original.mp3").Open();
            using var memory = new MemoryStream();
            await originalEntry.CopyToAsync(memory);
            Require(original.SequenceEqual(memory.ToArray()), "Original MP3 bytes were modified during export.");
        }
        // First press on a fresh track must auto-register the original MP3 without
        // navigating to any report editor. A series of taps is preserved verbatim.
        string tapId = new string('B', 64);
        byte[] tappedAudio = [2, 5, 9, 10, 40];
        await File.WriteAllBytesAsync(Path.Combine(root, tapId + ".mp3"), tappedAudio);
        DateTimeOffset origin = DateTimeOffset.UtcNow;
        var referenceTaps = new List<ManualBeatTap>();
        for (int index = 0; index < 20; index++)
        {
            // 150 BPM and up to 3 omitted hits; preserve original frame positions.
            int beatIndex = index < 12 ? index : index + 3;
            double second = .2 + beatIndex * .4;
            long frame = (long)Math.Round(second * Rate);
            var tap = new ManualBeatTap(frame, origin.AddSeconds(second), 180, 240);
            referenceTaps.Add(tap);
            await reports.AppendBeatTapAsync(tapId, "Tapped.mp3", "Tapped techno", "DJ",
                "SAVED MACHINE ANALYSIS", tap, default);
        }
        var withTaps = await new TrackReportStore(storage).ReadAllAsync(default);
        var enrolled = withTaps.Single(r => r.Id == tapId);
        Require(enrolled.Marks.Count == 0 && enrolled.BeatTaps.Count == referenceTaps.Count &&
            enrolled.BeatTaps[0].VisualDelayMilliseconds == 240 &&
            enrolled.BeatTaps.Select(t => t.Frame).SequenceEqual(referenceTaps.Select(t => t.Frame)),
            "Button presses did not auto-enroll and persist individual heard bass events.");
        var tempo = ManualTapTempoAnalyzer.Analyze(enrolled.BeatTaps);
        Require(tempo.Length > 0 && tempo.Any(s => s.EstimatedBpm is double bpm && Math.Abs(bpm - 150) < 1) &&
            tempo.Sum(s => s.InferredMissedBeats) >= 3,
            "Tap-tempo estimate did not tolerate three intentionally skipped beats.");

        // Explicit pauses and jumps start a new analysis region, not a fictitious
        // continuous tempo over unrelated sections.
        var secondRegion = Enumerable.Range(0, 12).Select(index =>
        {
            double sec = 24 + index * .5;
            return new ManualBeatTap((long)Math.Round(sec * Rate),
                origin.AddSeconds(sec), 180, 0);
        }).ToArray();
        var regions = ManualTapTempoAnalyzer.Analyze([.. referenceTaps, .. secondRegion]);
        Require(regions.Any(s => s.EstimatedBpm is double bpm && Math.Abs(bpm - 120) < 1) &&
            regions.Any(s => s.EstimatedBpm is double bpm && Math.Abs(bpm - 150) < 1),
            "The manual reporter merged separate 120 and 150 BPM sections.");
        CheckManualTapTempoDomain();

        string tappedZip = Path.Combine(root, "manual-beats.zip");
        await TrackReportArchive.CreateAsync(withTaps, tappedZip,
            key => Path.Combine(root, key + ".mp3"), default, includeAudio: true);
        using (var archive = ZipFile.OpenRead(tappedZip))
        {
            var tapEntry = archive.Entries.Single(e => e.FullName.Contains(tapId[..12]) &&
                e.FullName.EndsWith("manual-beat-taps.txt"));
            using var reader = new StreamReader(tapEntry.Open());
            string text = await reader.ReadToEndAsync();
            Require(text.Contains("150") && text.Contains("±180 ms") &&
                text.Contains("240 ms") && text.Contains("20 presses"),
                "Manual bass onset timings and uncertainty were missing from the exported ZIP.");
            using var corrections = new StreamReader(archive.Entries.Single(e =>
                e.FullName.Contains(tapId[..12]) && e.Name == "rhythm-correction.csv").Open());
            string evidence = await corrections.ReadToEndAsync();
            Require(evidence.Contains("tap_minus_onset_frames") && evidence.Contains("phase_change_frames") &&
                evidence.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == enrolled.BeatTaps.Count + 1,
                "The correction CSV must contain one reproducible decision row per raw tap.");
            using var audio = archive.Entries.Single(e => e.Name == "Tapped.mp3").Open();
            using var bytes = new MemoryStream();
            await audio.CopyToAsync(bytes);
            Require(bytes.ToArray().SequenceEqual(tappedAudio), "Tapping changed the original MP3.");
        }

        CheckFullAnalysisTraceParity();

        // Reproduce exact numeric traces without a real MP3 or a platform decoder.
        const int hop = Rate / 100;
        var energy = Enumerable.Repeat(new RhythmEnergy(.02f, .03f, .01f), 2400).ToArray();
        for (int i = 20; i < energy.Length; i += 40)
            energy[i] = new RhythmEnergy(.9f, .48f, .2f);
        var trace = new TrackRhythmTrace { Decoder = "synthetic" };
        long total = (long)energy.Length * hop;
        var traced = TrackRhythmAnalyzer.AnalyzeEnergy(energy, hop, total, default, trace);
        var untraced = TrackRhythmAnalyzer.AnalyzeEnergy(energy, hop, total);
        Require(traced.BeatFrames.SequenceEqual(untraced.BeatFrames) &&
            traced.Sections.SequenceEqual(untraced.Sections) &&
            trace.Energy.Count == energy.Length && trace.Onsets.Length == traced.CandidateOnsets &&
            trace.TempoScores is not null && trace.Attempts.Any(a => a.Decision is "accepted" or "accepted_with_gaps"),
            "Opt-in trace lost evidence or changed the actual analysis.");
        var wave = new TrackWaveform([], total, hop) { Rhythm = traced };
        var auditFlux = energy.Select((e, i) => new RhythmSpectrumFrame((long)i * hop,
            e.Low, e.Low, e.Mid, e.High, e.High)).ToArray();
        trace.AuditFlux = auditFlux;
        trace.AuditResult = RhythmJointDecoder.Analyze(auditFlux, total, default);
        var captured = ManualBeatTap.Capture(traced.BeatFrames[0] + 13, origin, 240, wave, "test-version");
        Require(captured.NearestBeatFrame == traced.BeatFrames[0] && captured.AppVersion == "test-version",
            "Manual taps did not preserve frame-accurate observed grid context.");
        await reports.AppendBeatTapAsync(tapId, "Tapped.mp3", "Tapped techno", "DJ",
            "SAVED MACHINE ANALYSIS", captured, default);
        var detailedReports = await reports.ReadAllAsync(default);
        var diagnosticReport = detailedReports.Single(r => r.Id == tapId);
        string detailedZip = Path.Combine(root, "detailed.zip");
        await TrackReportArchive.CreateAsync([diagnosticReport], detailedZip,
            key => Path.Combine(root, key + ".mp3"), default,
            (_, _) => Task.FromResult(new TrackDiagnosticSnapshot(wave, null, trace)),
            "test-version", "test-platform", includeAudio: true);
        using (var detailed = ZipFile.OpenRead(detailedZip))
        {
            string Read(string name)
            {
                using var reader = new StreamReader(detailed.Entries.Single(e => e.FullName.EndsWith("/" + name)).Open());
                return reader.ReadToEnd();
            }
            var rows = Read("energy.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Require(Read("rhythm-summary.json").Contains("\"analyzerVersion\"") &&
                Read("rhythm-summary.json").Contains("\"sampleRateHz\":48000"),
                "Research ZIP cannot be matched to the analyzer version and PCM clock.");
            Require(rows.Length == energy.Length + 1 && rows[1].StartsWith("0,0.02,0.03,0.01"),
                "Energy envelope was reduced, rounded or exported using locale-dependent numbers.");
            Require(Read("tempo-scores.csv").StartsWith("window,40,40.5,41", StringComparison.Ordinal) &&
                Read("periodicity-scores.csv").StartsWith("window,40,40.5,41", StringComparison.Ordinal) &&
                Read("predicted-beats.csv").StartsWith("frame", StringComparison.Ordinal) &&
                Read("raw-tempo-scores.csv").StartsWith("window,40,40.5,41", StringComparison.Ordinal) &&
                Read("confidence-scores.csv").StartsWith("window,40,40.5,41", StringComparison.Ordinal) &&
                Read("phase-scores.csv").StartsWith("window,40,40.5,41", StringComparison.Ordinal) &&
                Read("beat-evidence.csv").StartsWith("frame,confidence,correction_frames", StringComparison.Ordinal) &&
                Read("phase-hypotheses.csv").StartsWith("first_window,end_window_exclusive,bpm", StringComparison.Ordinal) &&
                Read("bridge-attempts.csv").StartsWith("start_frame,end_frame,bpm", StringComparison.Ordinal) &&
                Read("section-phase-path.csv").StartsWith("start_frame,end_frame,bpm", StringComparison.Ordinal) &&
                Read("metrical-pulses.csv").StartsWith("window,beat_bpm,subdivision_factor", StringComparison.Ordinal) &&
                Read("metric-root.csv").StartsWith("bpm,triple,strength", StringComparison.Ordinal) &&
                Read("section-attempts.csv").Contains("accepted") &&
                Read("tap-comparison.csv").Contains(captured.Frame.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "Full tempo alternatives, section decisions or tap comparison are missing.");
            var phaseAgreement = Read("phase-agreement.csv");
            Require(phaseAgreement.Contains(",audit-baseline,hybrid-tempogram,", StringComparison.Ordinal) &&
                phaseAgreement.Contains(",hybrid-tempogram,legacy-confirmed,", StringComparison.Ordinal),
                "Phase diagnostics omitted the hybrid tempogram.");
            var raw = JsonSerializer.Deserialize(Read("annotations.json"), TrackReportJson.Default.ListTrackIssueReport);
            Require(raw?.Single().BeatTaps[^1] == captured &&
                Read("analysis.txt") == "SAVED MACHINE ANALYSIS",
                "Detailed export changed the recorded analysis or raw manual tap.");
        }
        string compactZip = Path.Combine(root, "without-audio.zip");
        int analysisCalls = 0;
        await TrackReportArchive.CreateAsync([diagnosticReport], compactZip,
            key => Path.Combine(root, key + ".mp3"), default,
            (path, _) =>
            {
                Require(File.Exists(path), "Diagnostics-only export did not resolve the source.");
                analysisCalls++;
                return Task.FromResult(new TrackDiagnosticSnapshot(wave, null, trace));
            }, "test-version", "test-platform");
        using (var compact = ZipFile.OpenRead(compactZip))
        using (var full = ZipFile.OpenRead(detailedZip))
        {
            Require(analysisCalls == 1 && !compact.Entries.Any(e => e.Name == "Tapped.mp3"),
                "Diagnostics-only export omitted fresh analysis or included audio.");
            var expected = full.Entries.Where(e => e.Name != "Tapped.mp3").Select(e => e.FullName).Order().ToArray();
            Require(compact.Entries.Select(e => e.FullName).Order().SequenceEqual(expected),
                "Diagnostics-only export lost numerical or annotation entries.");
            foreach (var entry in compact.Entries.Where(e => e.FullName != "README.txt"))
            {
                using var left = entry.Open();
                using var right = full.GetEntry(entry.FullName)!.Open();
                using var leftBytes = new MemoryStream();
                using var rightBytes = new MemoryStream();
                await left.CopyToAsync(leftBytes);
                await right.CopyToAsync(rightBytes);
                Require(leftBytes.ToArray().SequenceEqual(rightBytes.ToArray()),
                    "Audio option changed diagnostic bytes: " + entry.FullName);
            }
        }
        string hybridZip = Path.Combine(root, "compact-typed.zip");
        await TrackReportArchive.CreateAsync([diagnosticReport], hybridZip, _ => Path.Combine(root, tapId + ".mp3"),
            default, (_, _) => Task.FromResult(new TrackDiagnosticSnapshot(wave, null, trace)),
            "test-version", "test-platform", compact: true);
        using (var hybrid = ZipFile.OpenRead(hybridZip))
        {
            Require(hybrid.Entries.Any(e => e.Name == "tables.json") &&
                hybrid.Entries.All(e => e.Name is not ("audit-flux.csv" or "Tapped.mp3")),
                "Compact export duplicated a logical table or linked the audio option to the format.");
            using var binary = hybrid.Entries.Single(e => e.Name == "audit-flux.lptr").Open();
            int rows = 0;
            BlockTrace.ReadRegularFloat32(binary, TrackDiagnosticCsv.AuditColumns.Split(','), hop, (frame, bands) =>
            {
                Require(frame == auditFlux[rows].Frame && bands.Length == 5, "Compact audit clock changed.");
                for (int band = 0; band < bands.Length; band++)
                    Require(BitConverter.SingleToInt32Bits(bands[band]) ==
                        BitConverter.SingleToInt32Bits(auditFlux[rows].Band(band)), "Compact audit lost float32 precision.");
                rows++;
            }, RhythmAuditFlux.MaxFrames, default);
            Require(rows == auditFlux.Length, "Compact export lost the final block.");
        }
        string ReplayWithoutTiming(string archivePath)
        {
            using var output = new StringWriter();
            var previous = Console.Out;
            try
            {
                Console.SetOut(output);
                RhythmReportReplay.Run(archivePath);
            }
            finally { Console.SetOut(previous); }
            return string.Join('\n', output.ToString().Split('\n').Where(line =>
                !line.StartsWith("Report:", StringComparison.Ordinal) &&
                !line.StartsWith("  rhythm replay ", StringComparison.Ordinal)));
        }
        Require(ReplayWithoutTiming(detailedZip) == ReplayWithoutTiming(hybridZip),
            "Typed audit export and legacy CSV changed the computed Replay output.");
        Console.WriteLine("OK: hybrid archive clock, float32 bit patterns and Replay parity.");

        string rhythmUnavailableZip = Path.Combine(root, "rhythm-unavailable.zip");
        int rhythmUnavailableErrors = await TrackReportArchive.CreateAsync([diagnosticReport], rhythmUnavailableZip,
            key => Path.Combine(root, key + ".mp3"), default,
            (_, _) => Task.FromResult(new TrackDiagnosticSnapshot(wave with { Rhythm = null }, null, trace)));
        using (var rhythmUnavailable = ZipFile.OpenRead(rhythmUnavailableZip))
        {
            using var phaseReader = new StreamReader(rhythmUnavailable.Entries.Single(e => e.Name == "phase-agreement.csv").Open());
            using var annotationReader = new StreamReader(rhythmUnavailable.Entries.Single(e => e.Name == "annotations.json").Open());
            var annotations = JsonSerializer.Deserialize(await annotationReader.ReadToEndAsync(),
                TrackReportJson.Default.ListTrackIssueReport);
            var rows = (await phaseReader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var legacyRows = rows.Where(row => row.Contains(",legacy-confirmed,", StringComparison.Ordinal)).ToArray();
            Require(rhythmUnavailableErrors == 0 &&
                annotations?.Single().BeatTaps[^1] == captured && legacyRows.Length > 0 &&
                legacyRows.All(row => row.TrimEnd().EndsWith(",insufficient", StringComparison.Ordinal)) &&
                rows.Any(row => row.Contains(",audit-baseline,hybrid-tempogram,", StringComparison.Ordinal)),
                "A missing production grid lost audit results or produced phase confidence.");
        }
        using var replayOutput = new StringWriter();
        var consoleOutput = Console.Out;
        try
        {
            Console.SetOut(replayOutput);
            RhythmReportReplay.Run(rhythmUnavailableZip);
        }
        finally
        {
            Console.SetOut(consoleOutput);
        }
        string replay = replayOutput.ToString();
        Require(replay.Contains("Archived confirmed BeatGrid unavailable", StringComparison.Ordinal) &&
            replay.Contains("replayed-confirmed 70ms series:", StringComparison.Ordinal) &&
            replay.Contains("hybrid-tempogram 70ms series:", StringComparison.Ordinal) &&
            !replay.Contains("exported-confirmed", StringComparison.Ordinal),
            "Replaying an archive without a confirmed grid should score the paths recomputed from the trace.");
        string missingZip = Path.Combine(root, "missing-original.zip");
        int missingErrors = await TrackReportArchive.CreateAsync([diagnosticReport], missingZip,
            _ => throw new FileNotFoundException("/private/path"), default,
            (_, _) => throw new InvalidOperationException("Must not decode a missing source."));
        using (var missing = ZipFile.OpenRead(missingZip))
        {
            Require(missingErrors == 1 && missing.Entries.Any(e => e.Name == "annotations.json") &&
                missing.Entries.Any(e => e.Name == "error.txt") && !missing.Entries.Any(e => e.Name == "Tapped.mp3"),
                "Missing audio discarded saved diagnostics or failed to report missing analysis.");
        }
        string annotationsZip = Path.Combine(root, "annotations-only.zip");
        var oldGrid = wave.Rhythm!;
        var annotated = diagnosticReport with
        {
            AdaptiveGrid = new(2, wave.TotalFrames, oldGrid, oldGrid, [], oldGrid.Sections),
            EffectiveBeatTaps = [captured]
        };
        int lightErrors = await TrackReportArchive.CreateAsync([annotated], annotationsZip,
            _ => throw new InvalidOperationException("Light export must not open the source."), default,
            (_, _) => throw new InvalidOperationException("Light export must not decode audio."), annotationsOnly: true);
        using (var light = ZipFile.OpenRead(annotationsZip))
        {
            using var entry = light.Entries.Single(e => e.Name == "annotations.json").Open();
            var saved = (await JsonSerializer.DeserializeAsync(entry, TrackReportJson.Default.ListTrackIssueReport))!.Single();
            using var manifest = new StreamReader(light.GetEntry("README.txt")!.Open());
            Require(lightErrors == 0 && light.Entries.Count == 5 && saved.AdaptiveGrid is null &&
                !light.Entries.Any(e => e.Name == "analysis-feedback.txt") &&
                saved.BeatTaps.SequenceEqual(annotated.BeatTaps) && saved.EffectiveBeatTaps!.SequenceEqual([captured]) &&
                saved.Marks.SequenceEqual(annotated.Marks) && manifest.ReadToEnd().Contains("annotations-only"),
                "Light export changed raw evidence or included derived data.");
        }
        Console.WriteLine($"OK: annotations-only ZIP preserves raw evidence ({new FileInfo(annotationsZip).Length} bytes, full fixture {new FileInfo(detailedZip).Length}).");
        string failedZip = Path.Combine(root, "diagnostic-failure.zip");
        await TrackReportArchive.CreateAsync([diagnosticReport], failedZip,
            key => Path.Combine(root, key + ".mp3"), default,
            (_, _) => Task.FromException<TrackDiagnosticSnapshot>(new InvalidDataException("/private/path")), includeAudio: true);
        using (var failed = ZipFile.OpenRead(failedZip))
        {
            using var reader = new StreamReader(failed.Entries.Single(e => e.Name == "error.txt").Open());
            Require(!reader.ReadToEnd().Contains("/private/path") && failed.Entries.Any(e => e.Name == "Tapped.mp3"),
                "A failed diagnostic pass exposed a path or discarded the original audio.");
        }

        await reports.ClearAsync(default);
        Require((await new TrackReportStore(storage).ReadAllAsync(default)).Length == 0 &&
            File.Exists(mp3), "Clearing reports deleted the original audio or failed to clear marks.");
        Console.WriteLine("OK: automatic manual-BPM enrollment, persistent sections and original-MP3 ZIP export.");
    }

    private static async Task CheckAdaptiveProposalPersistenceAsync(string root)
    {
        await CheckMixRhythmEvidenceAsync(root);

        string storage = Path.Combine(root, "adaptive-report.json");
        var reports = new TrackReportStore(storage);
        string id = new string('C', 64);
        long[] actual = Enumerable.Range(1, 8).Select(i => 24000L * i).ToArray();
        long[] baselineBeats = actual.Select(x => x + 4800).ToArray();
        var baseline = new TrackBeatGrid(120, baselineBeats[0], .9f, actual)
        {
            BeatFrames = baselineBeats,
            OnsetDiagnostics = actual.Select(x => new TrackOnsetDiagnostic(x, .9f, .9f)).ToArray()
        };
        var waveform = new TrackWaveform([], 240000, 1920) { Rhythm = baseline };
        var pass = Guid.NewGuid();
        var taps = actual.Select((x, i) => new ManualBeatTap(x + 2400,
            DateTimeOffset.UnixEpoch.AddMilliseconds(500 * i)) { PassId = pass }).ToArray();
        foreach (var tap in taps.Take(7))
            await reports.AppendBeatTapAsync(id, "Track.mp3", "Track", null, "baseline", tap, default, waveform);
        var saved = await reports.ReadTrackAsync(id, default);
        Require(saved?.AdaptiveGrid is not null &&
            AdaptiveGridAnalyzer.GetDisplayGrid(waveform, saved.AdaptiveGrid, true) is not null,
            "Persisted adaptive proposal could not be restored on its original baseline.");

        var track = new CachedTrack("Track.mp3", Path.Combine(root, "preview.pcm"), waveform);
        var duplicate = new CachedTrack("Track.mp3", track.Path, waveform);
        await reports.RestoreAcceptedGridAsync(id, track, default);
        await reports.RestoreAcceptedGridAsync(id, duplicate, default);
        Require(track.AcceptedRhythm is null && duplicate.AcceptedRhythm is null &&
            ReferenceEquals(track.EffectiveRhythm, baseline), "Existing preview preference implicitly accepted a grid.");
        var preview = saved!.AdaptiveGrid!.Grid;
        Require(await reports.SetAcceptedGridAsync(id, track, preview, default) &&
            track.AcceptedRhythm is not null && duplicate.AcceptedRhythm is not null &&
            track.EffectiveRhythm!.BeatFrames.SequenceEqual(preview.BeatFrames) &&
            duplicate.EffectiveRhythm!.BeatFrames.SequenceEqual(preview.BeatFrames) &&
            ReferenceEquals(track.Waveform.Rhythm, baseline),
            "Explicit acceptance failed to publish the same revision to live prepared instances.");
        var active = track.AcceptedRhythm;
        saved = await reports.ReadTrackAsync(id, default);
        Require(saved is { AcceptedGridRevision: 1, AcceptedGridAtUtc: not null, UseAdaptiveGrid: false } &&
            saved.AcceptedGrid is not null, "Accepted revision was not independently persisted.");

        // A failed disk replace may not change either the published grid
        // or the in-memory report. Simulate an obstructed target on this temp path.
        string backup = storage + ".bak";
        File.Move(storage, backup);
        Directory.CreateDirectory(storage);
        try
        {
            bool failed = false;
            try { await reports.SetAcceptedGridAsync(id, track, null, default); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            Require(failed && ReferenceEquals(track.AcceptedRhythm, active) &&
                (await reports.ReadTrackAsync(id, default))?.AcceptedGridRevision == 1,
                "Failed persistent reset changed the published or saved revision.");
        }
        finally
        {
            Directory.Delete(storage);
            File.Move(backup, storage);
        }

        await reports.SetAdaptiveGridEnabledAsync(id, true, default);
        await reports.AppendBeatTapAsync(id, "Track.mp3", "Track", null, "baseline", taps[^1], default, waveform);
        var revisedProposal = await reports.ReadTrackAsync(id, default);
        Require(revisedProposal?.AdaptiveGrid is not null &&
            !ReferenceEquals(revisedProposal.AdaptiveGrid.Grid, preview) &&
            ReferenceEquals(track.AcceptedRhythm, active) &&
            !await reports.SetAcceptedGridAsync(id, track, preview, default),
            "A new proposal altered the accepted grid or allowed an old gesture to adopt it.");
        ManualBeatTap[] expectedTaps = [.. taps, new ManualBeatTap(218400,
            DateTimeOffset.UnixEpoch.AddMilliseconds(4000)) { PassId = pass }];
        await reports.AppendBeatTapAsync(id, "Track.mp3", "Track", null, "baseline", expectedTaps[^1], default);
        await reports.SetAdaptiveGridEnabledAsync(id, false, default);
        saved = await reports.ReadTrackAsync(id, default);
        Require(saved is not null && saved.AdaptiveGrid is null && !saved.UseAdaptiveGrid &&
            saved.AcceptedGridRevision == 1 && saved.AcceptedGrid is not null &&
            saved.BeatTaps.SequenceEqual(expectedTaps) && saved.EffectiveBeatTaps!.SequenceEqual(expectedTaps),
            "Appending without waveform lost user evidence, preference or accepted snapshot.");

        string acceptedZip = Path.Combine(root, "accepted-annotations.zip");
        await TrackReportArchive.CreateAsync([saved!], acceptedZip,
            _ => throw new InvalidOperationException("Annotations-only export accessed audio."), default,
            annotationsOnly: true);
        using (var zip = ZipFile.OpenRead(acceptedZip))
        using (var entry = zip.Entries.Single(e => e.Name == "annotations.json").Open())
        {
            var exported = JsonSerializer.Deserialize(entry, TrackReportJson.Default.ListTrackIssueReport)!.Single();
            Require(exported.AcceptedGridRevision == 1 && exported.AcceptedGrid is not null &&
                exported.AdaptiveGrid is null && exported.BeatTaps.SequenceEqual(expectedTaps),
                "Annotations-only export lost an explicit grid selection or raw taps.");
        }

        // Restore from a fresh store, and fall back without deleting a stale
        // accepted revision after a same-duration baseline reanalysis.
        var restarted = new TrackReportStore(storage);
        var restored = new CachedTrack("Track.mp3", track.Path, waveform);
        var newer = new CachedTrack("Track.mp3", track.Path, waveform with
        {
            Rhythm = baseline with { BeatFrames = baselineBeats.Select(x => x + 120).ToArray(),
                FirstBeatFrame = baselineBeats[0] + 120 }
        });
        await restarted.RestoreAcceptedGridAsync(id, restored, default);
        await restarted.RestoreAcceptedGridAsync(id, newer, default);
        Require(restored.AcceptedRhythm is not null &&
            restored.EffectiveRhythm!.BeatFrames.SequenceEqual(preview.BeatFrames) &&
            newer.AcceptedRhythm is null && ReferenceEquals(newer.EffectiveRhythm, newer.Waveform.Rhythm) &&
            (await restarted.ReadTrackAsync(id, default))?.AcceptedGridRevision == 1,
            "Accepted snapshot failed restart or stale-baseline fallback.");
        Require(await restarted.SetAcceptedGridAsync(id, restored, null, default) &&
            restored.AcceptedRhythm is null && newer.AcceptedRhythm is null &&
            (await restarted.ReadTrackAsync(id, default)) is { AcceptedGrid: null, AcceptedGridRevision: 2 } reset &&
            reset.BeatTaps.SequenceEqual(expectedTaps), "Explicit reset lost raw evidence or failed to restore machine timing.");

        // Clear is also a publication, including already prepared tracks.
        var clearStore = new TrackReportStore(Path.Combine(root, "accepted-clear.json"));
        foreach (var tap in taps.Take(7))
            await clearStore.AppendBeatTapAsync(id, "Track.mp3", "Track", null, "baseline", tap, default, waveform);
        var clearReport = await clearStore.ReadTrackAsync(id, default);
        await clearStore.RestoreAcceptedGridAsync(id, restored, default);
        Require(await clearStore.SetAcceptedGridAsync(id, restored, clearReport!.AdaptiveGrid!.Grid, default),
            "Could not stage clear acceptance.");
        await clearStore.ClearAsync(default);
        Require(restored.AcceptedRhythm is null && (await clearStore.ReadAllAsync(default)).Length == 0,
            "Clearing reports retained a prepared accepted grid.");
    }

    private static void CheckFullAnalysisTraceParity()
    {
        foreach (bool silence in new[] { false, true })
        {
            var ordinary = TrackWaveform.Analyze(new DiagnosticParitySource(silence), default);
            var trace = new TrackRhythmTrace();
            var diagnostic = TrackWaveform.Analyze(new DiagnosticParitySource(silence), default, trace);
            Require(JsonSerializer.Serialize(ordinary) == JsonSerializer.Serialize(diagnostic) &&
                trace.StageTimings.Length > 0 && trace.AuditFlux.Count > 0,
                "Full diagnostic mode diverged from persisted analysis or omitted audit evidence.");
        }
    }

    private sealed class DiagnosticParitySource(bool silence) : Laveyana.Audio.IPcmSource
    {
        private int _frame;
        public int SampleRate => 48000;
        public int Read(Span<float> destination)
        {
            int frames = Math.Min(destination.Length/2, 8*SampleRate+1-_frame);
            for (int i = 0; i < frames; i++, _frame++)
            {
                int period = _frame < 4*SampleRate ? 24000 : 19200;
                double t = (_frame % period)/(double)SampleRate;
                float value = silence ? 0f : (float)(.6*Math.Exp(-50*t)*Math.Sin(Math.Tau*100*t));
                destination[2*i] = value;
                destination[2*i+1] = -value;
            }
            return frames;
        }
    }

    private static void CheckManualTapTempoDomain()
    {
        foreach (double bpm in new[] { 40d, 60, 120, 150, 210, 235, 240 })
        {
            var taps = Enumerable.Range(0, 10).Where(i => i != 4).Select(i =>
            {
                double seconds = 60 * i / bpm;
                return new ManualBeatTap((long)Math.Round(seconds * Rate), DateTimeOffset.UnixEpoch.AddSeconds(seconds));
            }).ToArray();
            var estimate = ManualTapTempoAnalyzer.Analyze(taps).Single();
            Require(estimate.EstimatedBpm == bpm && estimate.InferredMissedBeats == 1,
                $"Tap summary failed the {bpm} BPM pulse with one missing press.");
        }

        double[] gaps = [.5, .5, .5, .8, .5, .5, 1.5, .5, .5, .5, .5, .5, .5, .5, .5];
        var offGrid = new ManualBeatTap[gaps.Length + 1];
        offGrid[0] = new(0, DateTimeOffset.UnixEpoch);
        for (int i = 0; i < gaps.Length; i++)
        {
            long frame = offGrid[i].Frame + (long)Math.Round(gaps[i] * Rate);
            offGrid[i + 1] = new(frame, DateTimeOffset.UnixEpoch.AddSeconds(frame / (double)Rate));
        }
        var region = ManualTapTempoAnalyzer.Analyze(offGrid).Single();
        Require(region.EstimatedBpm is > 115 and < 125 && region.InferredMissedBeats == 2,
            "An off-grid interval was counted as a skipped press in the diagnostic summary.");
        Console.WriteLine("OK: tap-tempo range and skipped-beat counts use consistent evidence.");
    }
}


