#if LAVPULSE_NEXT_SHARED_UI
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Lists;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private TrackListQueryBar<TrackFile> _editorQuery = null!;
    private IReadOnlyList<TrackFile> _visibleTracks = [];
    private readonly Dictionary<TrackFile, int> _actualIndexes = new(ReferenceEqualityComparer.Instance);
    internal Func<TrackFile, TrackDisplayMetadata?>? SearchMetadata { get; set; }
    internal bool TryUnfocusSearch() => IsEditing && _editorQuery.TryUnfocus();

    private void AddQueryBars()
    {
        _editorQuery = Build("queue-editor");
        _editorQuery.IsVisible = false;
        _queue.Children.Insert(2, _editorQuery);
        _editorQuery.SizeChanged += (_, _) => UpdateQueueViewport();

        TrackListQueryBar<TrackFile> Build(string key)
        {
            var builder = new UiListQueryBuilder<TrackFile>()
                .SearchBy("file", file => file.Name)
                .SearchBy("title", file => SearchMetadata?.Invoke(file)?.Title)
                .SearchBy("artist", file => SearchMetadata?.Invoke(file)?.Artist)
                .SortBy("file", file => file.Name, StringComparer.CurrentCultureIgnoreCase)
                .SortBy("title", file => SearchMetadata?.Invoke(file)?.Title ?? file.Name, StringComparer.CurrentCultureIgnoreCase)
                .SortBy("artist", file => SearchMetadata?.Invoke(file)?.Artist, StringComparer.CurrentCultureIgnoreCase)
                .SortBy("size", file => file.SizeBytes);
            var bar = new TrackListQueryBar<TrackFile>(key, builder,
                [("file", "Имя файла"), ("title", "Название"), ("artist", "Исполнитель")],
                [("file", "Имя файла"), ("title", "Название"), ("artist", "Исполнитель"), ("size", "Размер файла")]);
            bar.Results += tracks =>
            {
                if (!IsEditing || !ReferenceEquals(bar, _editorQuery)) return;
                if (bar.IsProjected) EndDrag();
                _visibleTracks = tracks;
                _queueScroll.SetItems(tracks, bar.IsFiltered ? "По запросу ничего не найдено" : "Очередь пуста");
                UpdateQueueViewport();
            };
            return bar;
        }
    }

    private void UpdateQueryBars()
    {
        _editorQuery.IsVisible = IsEditing;
        if (IsEditing) _editorQuery.SetSource(_tracks);
        else
        {
            _visibleTracks = _tracks;
            _queueScroll.SetItems(_tracks, "Очередь пуста");
        }
    }

    private void UpdateSearchSource(IReadOnlyList<TrackFile> original, bool changed)
    {
        if (changed)
        {
            _actualIndexes.Clear();
            for (int i = 0; i < original.Count; i++) _actualIndexes.TryAdd(original[i], i);
        }
        // The player is always a projection of actual playback order, never
        // of saved search or sort preferences from the queue editor.
        if (!IsEditing)
        {
            _visibleTracks = original;
            _queueScroll.SetItems(original, "Очередь пуста");
            return;
        }
        if (changed)
        {
            _visibleTracks = _editorQuery.IsProjected
                ? _visibleTracks.Where(_actualIndexes.ContainsKey).ToArray()
                : original;
            _queueScroll.SetItems(_visibleTracks, "Очередь пуста");
            _editorQuery.SetSource(original);
        }
        else _queueScroll.SetItems(_visibleTracks, _editorQuery.IsFiltered ? "По запросу ничего не найдено" : "Очередь пуста");
    }
}
#endif
