using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Themes;
using SharedUi = Laveyana.Maui.UI.Controls.Ui;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private LocalPerformanceRun? _performance;

    private void StartPerformanceRun(bool detailed)
    {
        StopPerformanceRun();
        _performance = new(detailed);
        _playback.SetRenderMetrics(_performance.Audio);
        if (detailed) _view.StartFrameMeasurement();
    }

    private void StopPerformanceRun()
    {
        if (_performance is not { Running: true } run) return;
        _playback.SetRenderMetrics(null);
        _view.StopFrameMeasurement();
        run.Frames = run.Detailed ? _view.FrameMeasurement : default;
        run.Stop();
    }

    private View CreatePerformanceView()
    {
        var status = SharedUi.Text("", 12, UiColorRole.Muted);
        var detailed = new CheckBox { IsChecked = _performance?.Detailed ?? false };
        SemanticProperties.SetDescription(detailed, "Дополнительно измерять обновления экрана и память");
        var explanation = SharedUi.Text("Расширенный сбор добавляет экранные счётчики и выборки памяти. " +
            "Экспорт копирует JSON в буфер обмена по запросу.", 11, UiColorRole.Muted);
        var comment = new Entry { Placeholder = "Комментарий к проблеме (необязательно)", MaxLength = 160 };
        var start = SharedUi.Button("Начать новую сессию", primary: true);
        var finish = SharedUi.Button("Завершить сбор");
        var reset = SharedUi.Button("Сбросить");
        var mark = SharedUi.Button("Отметить проблему");
        var refresh = SharedUi.Button("Обновить показатели");
        var export = SharedUi.Button("Копировать системный JSON");

        void Refresh()
        {
            bool running = _performance?.Running == true;
            finish.IsEnabled = mark.IsEnabled = running;
            reset.IsEnabled = export.IsEnabled = refresh.IsEnabled = _performance is not null;
            if (_performance is not { } run)
            {
                status.Text = "Сбор выключен";
                return;
            }

            var data = run.Audio.Snapshot();
            status.Text = $"{(running ? "Сбор включён" : "Сбор завершён")} · {run.Elapsed.TotalSeconds:F1} с\n" +
                $"Блоки: {data.Blocks} · больше бюджета: {data.LateBlocks}\n" +
                $"P99: {data.P99Ms:F2} мс · максимум: {data.MaxMs:F2} мс\n" +
                $"Отметки: {run.MarkerCount}/64 · буфер аудиогистограммы: 2056 Б";
        }

        start.Clicked += (_, _) => { StartPerformanceRun(detailed.IsChecked); Refresh(); };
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
            var frames = run.Running && run.Detailed ? _view.FrameMeasurement : run.Frames;
            try
            {
                string json = run.Export(frames);
                await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.SetTextAsync(json);
                Refresh();
                status.Text += $"\nСкопировано {Encoding.UTF8.GetByteCount(json)} Б.";
            }
            catch (Exception)
            {
                status.Text = "Не удалось записать системный отчёт в буфер обмена.";
            }
        };

        Refresh();
        return new VerticalStackLayout
        {
            Spacing = 7,
            Children = { explanation, detailed, start, finish, refresh, status, comment, mark, export, reset }
        };
    }

    private sealed class LocalPerformanceRun
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: false);
        private readonly int[] _collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        private readonly (long Timestamp, string? Comment)[] _markers = new (long, string?)[64];
        private readonly CancellationTokenSource? _memoryStop;
        private int _next, _count;
        private long _peakManaged, _peakProcess, _end, _endAllocated;
        private readonly int[] _endCollections = new int[3];

        public LocalPerformanceRun(bool detailed)
        {
            Detailed = detailed;
            if (detailed)
            {
                _memoryStop = new();
                _ = SampleMemoryAsync(_memoryStop);
            }
        }

        public bool Detailed { get; }
        public bool Running => _end == 0;
        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start, Running ? Stopwatch.GetTimestamp() : _end);
        public PlaybackRenderMetrics Audio { get; } = new();
        public (long Ticks, long Updates, long Invalidations) Frames { get; set; }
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
            using (var timer = new PeriodicTimer(TimeSpan.FromSeconds(5)))
            {
                try
                {
                    do
                    {
                        Volatile.Write(ref _peakManaged, Math.Max(_peakManaged, GC.GetTotalMemory(false)));
                        long resident = ReadWorkingSet();
                        Volatile.Write(ref _peakProcess, Math.Max(_peakProcess, resident));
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

        public string Export((long Ticks, long Updates, long Invalidations) frames)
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
                json.WriteNumber("blocks", timing.Blocks);
                json.WriteNumber("lateBlocks", timing.LateBlocks);
                json.WriteNumber("p50Ms", timing.MedianMs);
                json.WriteNumber("p95Ms", timing.P95Ms);
                json.WriteNumber("p99Ms", timing.P99Ms);
                json.WriteNumber("p999Ms", timing.P999Ms);
                json.WriteNumber("maxMs", timing.MaxMs);
                json.WriteEndObject();
                if (Detailed)
                {
                    json.WriteStartObject("displayCallbacks");
                    json.WriteNumber("ticks", frames.Ticks);
                    json.WriteNumber("updates", frames.Updates);
                    json.WriteNumber("spectrumInvalidations", frames.Invalidations);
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
    }
}
