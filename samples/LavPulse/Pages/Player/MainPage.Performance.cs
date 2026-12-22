using Laveyana.Audio.Playback.Telemetry;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Themes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;
using SharedUi = Laveyana.Maui.UI.Controls.Ui;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private LocalPerformanceRun? _performance;

    private void StartPerformanceRun(bool detailed, int seconds)
    {
        StopPerformanceRun();
        _diagnosticFrames = false;
        _view.StopFrameMeasurement();
        if (detailed) _view.StartFrameMeasurement();
        _performance = new(detailed, seconds, ReadPerformanceCounters, () => _playback.PcmPrefetch);
        _playback.SetRenderMetrics(_performance.Audio);
    }

    private void StopPerformanceRun()
    {
        if (_performance is not { Running: true } run) return;
        _playback.SetRenderMetrics(null);
        _view.StopFrameMeasurement();
        run.Frames = run.Detailed ? ReadPerformanceCounters() : default;
        if (run.Detailed) run.FrameTimings = _view.FrameTimingMeasurement;
        run.Stop();
        UpdateDiagnosticInstrumentation();
    }

    private FrameCounters ReadPerformanceCounters()
    {
        var (ticks, updates, invalidations) = _view.FrameMeasurement;
        var (draws, elapsed, maximum) = _view.SpectrumDrawMeasurement;
        return new(ticks, updates, invalidations, draws, elapsed, maximum);
    }

    private readonly record struct FrameCounters(long Ticks, long Updates, long Invalidations,
        long Draws, long DrawTicks, long MaxDrawTicks);

    private View CreatePerformanceView()
    {
        var status = SharedUi.Text("", 12, UiColorRole.Muted, font: "Inter");
        var detailed = new CheckBox { IsChecked = _performance?.Detailed ?? false };
        int[] intervals = [1, 5, 15, 60];
        int periodSeconds = _performance?.Seconds ?? 5;
        var period = SharedUi.Button($"Интервал диагностики · {periodSeconds}\u00a0с", font: "Inter");
        period.Clicked += async (_, _) =>
        {
            var options = intervals.Select(seconds => new ActionMenuOption(seconds.ToString(), $"{seconds}\u00a0с",
                Selected: seconds == periodSeconds)).ToArray();
            if (!int.TryParse(await PlayerView.ChooseDropdownAsync(period, "Интервал диагностики", options), out int selected)) return;
            periodSeconds = selected;
            period.Text = $"Интервал диагностики · {periodSeconds}\u00a0с";
        };
        SemanticProperties.SetDescription(detailed, "Дополнительно измерять обновления экрана и память");
        var explanation = SharedUi.Text("Расширенный сбор добавляет фактические вызовы Draw, счётчики PCM и выборки памяти.",
            11, UiColorRole.Muted, font: "Inter");
        var comment = new Entry { Placeholder = "Комментарий к проблеме (необязательно)", MaxLength = 160 };
        var start = SharedUi.Button("Начать новую сессию", primary: true);
        var finish = SharedUi.Button("Завершить сбор");
        var reset = SharedUi.Button("Сбросить");
        var mark = SharedUi.Button("Отметить проблему");
        var refresh = SharedUi.Button("Обновить показатели");
        var export = SharedUi.Button("Копировать системный JSON");
        var shareJson = SharedUi.Button("Сохранить или отправить JSON");
        var shareZip = SharedUi.Button("Сохранить или отправить ZIP");

        void Refresh()
        {
            bool running = _performance?.Running == true;
            finish.IsEnabled = mark.IsEnabled = running;
            reset.IsEnabled = export.IsEnabled = refresh.IsEnabled = shareJson.IsEnabled = shareZip.IsEnabled = _performance is not null;
            if (_performance is not { } run)
            {
                status.Text = "Сбор выключен";
                return;
            }

            var data = run.Audio.Snapshot();
            status.Text = $"{(running ? "Сбор включён" : "Сбор завершён")} · {run.Elapsed.TotalSeconds:F1} с\n" +
                $"Блоки: {data.Blocks} · больше бюджета: {data.LateBlocks}\n" +
                $"P99: {data.P99Ms:F2} мс · максимум: {data.MaxMs:F2} мс\n" +
                $"Отметки: {run.MarkerCount}/64 · до 120 интервалов по {run.Seconds} с";
        }

        start.Clicked += (_, _) => { StartPerformanceRun(detailed.IsChecked, periodSeconds); Refresh(); };
        finish.Clicked += (_, _) => { StopPerformanceRun(); Refresh(); };
        reset.Clicked += (_, _) => { StopPerformanceRun(); _performance = null; Refresh(); };
        mark.Clicked += (_, _) =>
        {
            _performance?.Mark(comment.Text);
            comment.Text = "";
            Refresh();
        };
        refresh.Clicked += (_, _) => Refresh();
        export.Clicked += async (_, _) =>
        {
            if (_performance is not { } run) return;
            var frames = run.Running && run.Detailed ? ReadPerformanceCounters() : run.Frames;
            try
            {
                var timing = run.Running && run.Detailed ? _view.FrameTimingMeasurement : run.FrameTimings;
                string json = run.Export(frames, timing);
                await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.SetTextAsync(json);
                Refresh();
                status.Text += $"\nСкопировано {Encoding.UTF8.GetByteCount(json)} Б.";
            }
            catch (Exception)
            {
                status.Text = "Не удалось записать системный отчёт в буфер обмена.";
            }
        };
        shareJson.Clicked += async (_, _) => await SharePerformanceAsync(zip: false);
        shareZip.Clicked += async (_, _) => await SharePerformanceAsync(zip: true);

        async Task SharePerformanceAsync(bool zip)
        {
            if (_performance is not { } run) return;
            shareJson.IsEnabled = shareZip.IsEnabled = false;
            string? temporary = null;
            try
            {
                var frames = run.Running && run.Detailed ? ReadPerformanceCounters() : run.Frames;
                var timing = run.Running && run.Detailed ? _view.FrameTimingMeasurement : run.FrameTimings;
                string payload = run.Export(frames, timing);
                string name = "LavPulse_Performance_" + Guid.NewGuid().ToString("N") + (zip ? ".zip" : ".json");
                string path = Path.Combine(FileSystem.CacheDirectory, name);
                temporary = path + ".tmp";
                if (zip)
                {
                    using var archive = ZipFile.Open(temporary, ZipArchiveMode.Create);
                    await using var stream = archive.CreateEntry("performance.json").Open();
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(payload), _lifetime.Token);
                }
                else await File.WriteAllTextAsync(temporary, payload, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                await Share.Default.RequestAsync(new ShareFileRequest("Экспорт диагностики LavPulse", new ShareFile(path)));
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception)
            {
                status.Text = "Не удалось экспортировать системный отчёт.";
            }
            finally
            {
                if (temporary is not null) CachedTrack.DeleteCacheFile(temporary);
                shareJson.IsEnabled = shareZip.IsEnabled = _performance is not null;
            }
        }

        Refresh();
        return new VerticalStackLayout
        {
            Spacing = 7,
            Children = { explanation, detailed, period, start, finish, refresh, status, comment, mark, export, shareJson, shareZip, reset }
        };
    }

    private sealed class LocalPerformanceRun
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: false);
        private readonly int[] _collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        private readonly (long Timestamp, string? Comment)[] _markers = new (long, string?)[64];
        private readonly CancellationTokenSource? _memoryStop;
        private readonly PlaybackRenderTimeline _timeline;
        private readonly SystemSample[] _samples = new SystemSample[PlaybackRenderTimeline.Capacity];
        private readonly Func<FrameCounters> _frames;
        private readonly Func<PcmPrefetchStatistics> _pcm;
        private int _sampleNext, _sampleCount;
        private int _next, _count;
        private long _peakManaged, _peakProcess, _end, _endAllocated;
        private readonly int[] _endCollections = new int[3];

        public LocalPerformanceRun(bool detailed, int seconds, Func<FrameCounters> frames, Func<PcmPrefetchStatistics> pcm)
        {
            Detailed = detailed;
            Seconds = seconds;
            _timeline = new(_start, seconds);
            Audio = new(_timeline);
            _frames = frames;
            _pcm = pcm;
            if (detailed)
            {
                _memoryStop = new();
                _ = SampleMemoryAsync(_memoryStop);
            }
        }

        public bool Detailed { get; }
        public int Seconds { get; }
        public bool Running => _end == 0;
        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start, Running ? Stopwatch.GetTimestamp() : _end);
        public PlaybackRenderMetrics Audio { get; }
        public FrameCounters Frames { get; set; }
        public (UiFrameTiming Callbacks, UiFrameTiming Updates) FrameTimings { get; set; }
        public int MarkerCount => _count;

        public void Mark(string? comment)
        {
            if (!Running) return;
            _markers[_next] = (Stopwatch.GetTimestamp(), comment);
            _next = (_next + 1) % _markers.Length;
            _count = Math.Min(_count + 1, _markers.Length);
        }

        public void Stop()
        {
            if (!Running) return;
            _endAllocated = GC.GetTotalAllocatedBytes(false);
            for (int i = 0; i < _endCollections.Length; i++) _endCollections[i] = GC.CollectionCount(i);
            _end = Stopwatch.GetTimestamp();
            _memoryStop?.Cancel();
        }

        private async Task SampleMemoryAsync(CancellationTokenSource stop)
        {
            using (stop)
            using (var timer = new PeriodicTimer(TimeSpan.FromSeconds(Seconds)))
            {
                try
                {
                    do
                    {
                        long managed = GC.GetTotalMemory(false);
                        Volatile.Write(ref _peakManaged, Math.Max(_peakManaged, managed));
                        long resident = ReadWorkingSet();
                        Volatile.Write(ref _peakProcess, Math.Max(_peakProcess, resident));
                        var sample = new SystemSample(Stopwatch.GetElapsedTime(_start).TotalSeconds, _frames(), _pcm(),
                            managed, resident, GC.GetTotalAllocatedBytes(false), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
                        lock (_samples)
                        {
                            _samples[_sampleNext] = sample;
                            _sampleNext = (_sampleNext + 1) % _samples.Length;
                            _sampleCount = Math.Min(_sampleCount + 1, _samples.Length);
                        }
                    }
                    while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }

        private static long ReadWorkingSet()
        {
            try { return Environment.WorkingSet; }
            catch (PlatformNotSupportedException) { return 0; }
        }

        private readonly record struct SystemSample(double Seconds, FrameCounters Frames, PcmPrefetchStatistics Pcm,
            long Managed, long Resident, long Allocated, int Gen0, int Gen1, int Gen2);

        public string Export(FrameCounters frames, (UiFrameTiming Callbacks, UiFrameTiming Updates) frameTimings)
        {
            using var output = new MemoryStream();
            using (var json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
            {
                var timing = Audio.Snapshot();
                json.WriteStartObject();
                json.WriteNumber("version", 1);
                json.WriteString("appVersion", typeof(MainPage).Assembly.GetName().Version?.ToString());
                json.WriteString("platform", DeviceInfo.Platform.ToString());
                json.WriteNumber("elapsedSeconds", Elapsed.TotalSeconds);
                json.WriteBoolean("running", Running);
                json.WriteBoolean("detailed", Detailed);
                json.WriteStartObject("managedRender");
                WriteTiming(json, timing);
                json.WriteEndObject();
                WriteTimeline(json);
                if (Detailed)
                {
                    json.WriteStartObject("displayCallbacks");
                    json.WriteNumber("ticks", frames.Ticks);
                    json.WriteNumber("updates", frames.Updates);
                    json.WriteNumber("spectrumInvalidations", frames.Invalidations);
                    json.WriteNumber("spectrumDraws", frames.Draws);
                    json.WriteNumber("spectrumDrawTotalMs", frames.DrawTicks * 1000d / Stopwatch.Frequency);
                    json.WriteNumber("spectrumDrawMaxMs", frames.MaxDrawTicks * 1000d / Stopwatch.Frequency);
                    WriteUiTiming(json, "callbackIntervals", frameTimings.Callbacks);
                    WriteUiTiming(json, "managedUiUpdate", frameTimings.Updates);
                    json.WriteEndObject();
                    json.WriteStartObject("memory");
                    json.WriteNumber("sampledPeakManagedBytes", Volatile.Read(ref _peakManaged));
                    json.WriteNumber("sampledPeakWorkingSetBytes", Volatile.Read(ref _peakProcess));
                    json.WriteNumber("processAllocatedBytes", (Running ? GC.GetTotalAllocatedBytes(false) : _endAllocated) - _allocated);
                    for (int i = 0; i < _collections.Length; i++)
                        json.WriteNumber($"gen{i}Collections", (Running ? GC.CollectionCount(i) : _endCollections[i]) - _collections[i]);
                    json.WriteEndObject();
                }
                json.WriteStartArray("marks");
                for (int i = 0; i < _count; i++)
                {
                    var mark = _markers[(_next + _markers.Length - _count + i) % _markers.Length];
                    json.WriteStartObject();
                    json.WriteNumber("seconds", Stopwatch.GetElapsedTime(_start, mark.Timestamp).TotalSeconds);
                    if (!string.IsNullOrWhiteSpace(mark.Comment)) json.WriteString("comment", mark.Comment);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }

        private static void WriteUiTiming(Utf8JsonWriter json, string name, UiFrameTiming timing)
        {
            json.WriteStartObject(name);
            json.WriteNumber("samples", timing.Samples);
            json.WriteNumber("meanMs", timing.MeanMs);
            json.WriteNumber("p50Ms", timing.P50Ms);
            json.WriteNumber("p95Ms", timing.P95Ms);
            json.WriteNumber("p99Ms", timing.P99Ms);
            json.WriteNumber("p999Ms", timing.P999Ms);
            json.WriteNumber("maxMs", timing.MaxMs);
            json.WriteNumber("above30FpsBudget", timing.OverBudget30Fps);
            json.WriteNumber("above60FpsBudget", timing.OverBudget60Fps);
            json.WriteNumber("above90FpsBudget", timing.OverBudget90Fps);
            json.WriteNumber("above120FpsBudget", timing.OverBudget120Fps);
            json.WriteEndObject();
        }

        private static void WriteTiming(Utf8JsonWriter json, RenderTiming timing)
        {
            json.WriteNumber("blocks", timing.Blocks);
            json.WriteNumber("lateBlocks", timing.LateBlocks);
            json.WriteNumber("p50Ms", timing.MedianMs);
            json.WriteNumber("p95Ms", timing.P95Ms);
            json.WriteNumber("p99Ms", timing.P99Ms);
            json.WriteNumber("p999Ms", timing.P999Ms);
            json.WriteNumber("maxMs", timing.MaxMs);
        }

        private void WriteTimeline(Utf8JsonWriter json)
        {
            long now = Running ? Stopwatch.GetTimestamp() : _end;
            double elapsed = Stopwatch.GetElapsedTime(_start, now).TotalSeconds;
            json.WriteStartObject("timeline");
            json.WriteNumber("intervalSeconds", Seconds);
            json.WriteNumber("capacity", PlaybackRenderTimeline.Capacity);
            json.WriteNumber("skippedRenderSamples", _timeline.Skipped);
            json.WriteStartArray("renderIntervals");
            foreach (var frame in _timeline.Snapshot(now))
            {
                json.WriteStartObject();
                json.WriteNumber("fromSeconds", (double)frame.Index * Seconds);
                json.WriteNumber("toSeconds", Math.Min(elapsed, (double)(frame.Index + 1) * Seconds));
                WriteTiming(json, frame.Timing);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            if (Detailed)
            {
                json.WriteStartArray("cumulativeSystemSamples");
                lock (_samples)
                    for (int i = 0; i < _sampleCount; i++)
                    {
                        var sample = _samples[(_sampleNext + _samples.Length - _sampleCount + i) % _samples.Length];
                        json.WriteStartObject();
                        json.WriteNumber("seconds", sample.Seconds);
                        json.WriteNumber("displayTicks", sample.Frames.Ticks);
                        json.WriteNumber("frameUpdates", sample.Frames.Updates);
                        json.WriteNumber("spectrumInvalidations", sample.Frames.Invalidations);
                        json.WriteNumber("spectrumDraws", sample.Frames.Draws);
                        json.WriteNumber("spectrumDrawTotalMs", sample.Frames.DrawTicks * 1000d / Stopwatch.Frequency);
                        json.WriteNumber("pcmSourceFrames", sample.Pcm.SourceFrames);
                        json.WriteNumber("pcmSilenceFrames", sample.Pcm.SilenceFrames);
                        json.WriteNumber("pcmStarvedReads", sample.Pcm.StarvedReads);
                        json.WriteNumber("managedBytes", sample.Managed);
                        json.WriteNumber("workingSetBytes", sample.Resident);
                        json.WriteNumber("processAllocatedBytes", sample.Allocated);
                        json.WriteNumber("gen0Collections", sample.Gen0);
                        json.WriteNumber("gen1Collections", sample.Gen1);
                        json.WriteNumber("gen2Collections", sample.Gen2);
                        json.WriteEndObject();
                    }
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }
    }
}
