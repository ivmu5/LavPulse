#if LAVPULSE_NEXT_SHARED_UI
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Lists;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private TrackListQueryBar<TrackFile> _playerQuery = null!, _editorQuery = null!;
    private TrackListQueryBar<TrackFile> ActiveQuery => IsEditing ? _editorQuery : _playerQuery;
    private IReadOnlyList<TrackFile> _visibleTracks = [];
    private readonly Dictionary<TrackFile, int> _actualIndexes = new(ReferenceEqualityComparer.Instance);
    internal Func<TrackFile, TrackDisplayMetadata?>? SearchMetadata { get; set; }
    internal bool TryClearFocusedSearch() => ActiveQuery.TryClearFocused();

    private void AddQueryBars()
    {
        var openEditor = MixerStyle.IconButton("player_edit.png", 42);
        SemanticProperties.SetDescription(openEditor, "Редактировать очередь");
        openEditor.Clicked += (_, _) => OpenEditor();
        _playerQuery = Build("queue", openEditor);
        _editorQuery = Build("queue-editor");
        _editorQuery.IsVisible = false;
        _queue.Children.Insert(1, _playerQuery);
        _queue.Children.Insert(3, _editorQuery);
        _playerQuery.SizeChanged += (_, _) => UpdateQueueViewport();
        _editorQuery.SizeChanged += (_, _) => UpdateQueueViewport();

        TrackListQueryBar<TrackFile> Build(string key, View? edit = null)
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
                [("file", "Имя файла"), ("title", "Название"), ("artist", "Исполнитель"), ("size", "Размер файла")], edit);
            bar.Results += tracks =>
            {
                if (!ReferenceEquals(bar, ActiveQuery)) return;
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
        _playerQuery.IsVisible = !IsEditing && !_showRecommendations;
        _editorQuery.IsVisible = IsEditing;
        ActiveQuery.SetSource(_tracks);
    }

    private void UpdateSearchSource(IReadOnlyList<TrackFile> original, bool changed)
    {
        if (changed)
        {
            _actualIndexes.Clear();
            for (int i = 0; i < original.Count; i++) _actualIndexes.TryAdd(original[i], i);
            _visibleTracks = ActiveQuery.IsProjected
                ? _visibleTracks.Where(_actualIndexes.ContainsKey).ToArray()
                : original;
            _queueScroll.SetItems(_visibleTracks, "Очередь пуста");
            ActiveQuery.SetSource(original);
        }
        else _queueScroll.SetItems(_visibleTracks, ActiveQuery.IsFiltered ? "По запросу ничего не найдено" : "Очередь пуста");
    }
}
#endif
