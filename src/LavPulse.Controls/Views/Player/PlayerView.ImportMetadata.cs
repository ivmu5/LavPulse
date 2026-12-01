using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    /// <summary>Review one batch without replacing the library panel or interrupting playback.</summary>
    public async Task<TrackDisplayMetadata[]?> ReviewImportMetadataAsync(
        IReadOnlyList<TrackImportMetadataProposal> proposals, CancellationToken token)
    {
        if (proposals.Count == 0) return [];
        while (_actionOverlayResult is { } busy) await busy.Task.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = proposals.Select(x => x.Suggested).ToArray();
        int index = 0;

        var heading = MixerStyle.Label("Уточнение метаданных", 19, bold: true);
        var count = MixerStyle.Label("", 13, MixerColor.Muted);
        var file = MixerStyle.Label("", 13, MixerColor.Muted);
        var fields = new VerticalStackLayout { Spacing = 10 };
        var preview = MixerStyle.Label("", 16, bold: true);
        var previewCard = new Border();
        MixerStyle.StyleCard(previewCard, new VerticalStackLayout { Spacing = 5, Children =
            { MixerStyle.Label("Будет сохранено", 12, MixerColor.Muted), preview } });
        var bulkTags = MixerStyle.Button("Все из метаданных");
        var bulkNames = MixerStyle.Button("Все из имён файлов");
        var bulk = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        bulk.Add(bulkTags); bulk.Add(bulkNames, column: 1);
        var body = new VerticalStackLayout { Spacing = 10, Children =
            { MixerStyle.Label("Выберите исполнителя и название независимо. Можно смешивать источники.", 13),
              bulk, file, fields, previewCard } };
        var scroll = new ScrollView { Content = body };
        var previous = MixerStyle.Button("Назад");
        var next = MixerStyle.Button("Далее");
        var nav = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        nav.Add(previous); nav.Add(next, column: 1);
        var cancel = MixerStyle.Button("Не менять");
        var save = MixerStyle.Button("Сохранить все", primary: true);
        var footer = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        footer.Add(cancel); footer.Add(save, column: 1);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star),
            new(GridLength.Auto), new(GridLength.Auto)], RowSpacing = 8 };
        layout.Add(new VerticalStackLayout { Spacing = 3, Children = { heading, count } });
        layout.Add(scroll, row: 1); layout.Add(nav, row: 2); layout.Add(footer, row: 3);
        var card = new Border { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        MixerStyle.StyleCard(card, layout);
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        var overlay = new Grid { Padding = 12 };
        MixerStyle.UseColor(overlay, BackgroundColorProperty, MixerColor.Scrim);
        overlay.Add(card);
        overlay.SizeChanged += (_, _) =>
        {
            if (overlay.Width > 24) card.WidthRequest = Math.Min(680, overlay.Width - 24);
            if (overlay.Height > 24) card.HeightRequest = Math.Min(680, overlay.Height - 24);
        };

        void Refresh()
        {
            var proposal = proposals[index];
            var value = values[index];
            count.Text = $"Трек {index + 1} из {proposals.Count} · Сохранение применит выбранные варианты ко всей группе";
            file.Text = proposal.FileName;
            previous.IsEnabled = index > 0;
            next.IsEnabled = index < proposals.Count - 1;
            fields.Children.Clear();
            AddField("Исполнитель", proposal.TaggedArtist, proposal.Parsed.Artist!, value.Artist,
                proposal.ArtistConflict, selected => values[index] = value with { Artist = selected });
            AddField("Название трека", proposal.TaggedTitle, proposal.Parsed.Title, value.Title,
                proposal.TitleConflict, selected => values[index] = value with { Title = selected });
            preview.Text = (string.IsNullOrWhiteSpace(value.Artist) ? "" : value.Artist + " — ") + value.Title;
        }

        void AddField(string label, string? tagged, string parsed, string? selected, bool conflict, Action<string> choose)
        {
            fields.Add(MixerStyle.Label(label, 14, bold: true));
            if (!conflict)
            {
                fields.Add(MixerStyle.Label(selected ?? "Не указан", 14));
                return;
            }
            var options = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
            options.Add(Choice("Из метаданных", tagged!));
            options.Add(Choice("Из имени файла", parsed), column: 1);
            fields.Add(options);
            Button Choice(string source, string value)
            {
                bool active = string.Equals(selected, value, StringComparison.Ordinal);
                var button = MixerStyle.Button((active ? "✓ " : "") + source + "\n" + value);
                button.LineBreakMode = LineBreakMode.WordWrap;
                button.MinimumHeightRequest = 76;
                if (active) MixerStyle.UseColor(button, BackgroundColorProperty, MixerColor.Selected);
                MixerStyle.UseReadableButtonText(button);
                SemanticProperties.SetDescription(button, source + ": " + value + (active ? ", выбрано" : ""));
                button.Clicked += (_, _) => { choose(value); Refresh(); };
                return button;
            }
        }

        previous.Clicked += (_, _) => { if (index > 0) { index--; Refresh(); } };
        next.Clicked += (_, _) => { if (index + 1 < proposals.Count) { index++; Refresh(); } };
        bulkTags.Clicked += (_, _) => { for (int i = 0; i < values.Length; i++) values[i] = proposals[i].Suggested; Refresh(); };
        bulkNames.Clicked += (_, _) => { for (int i = 0; i < values.Length; i++) values[i] = proposals[i].Parsed; Refresh(); };
        cancel.Clicked += (_, _) => CompleteOverlay(completion, null);
        save.Clicked += (_, _) => CompleteOverlay(completion, "save");
        Refresh();

        _actionOverlayResult = completion;
        _bodyWasEnabled = _body.IsEnabled; _panelWasEnabled = _panelHost.IsEnabled;
        _bodyWasTransparent = _body.InputTransparent; _panelWasTransparent = _panelHost.InputTransparent;
        _actionOverlayHost.Content = overlay;
        _body.InputTransparent = _panelHost.InputTransparent = true;
        _body.IsEnabled = _panelHost.IsEnabled = false;
        _actionOverlayHost.IsVisible = true;
        try { return await completion.Task.WaitAsync(token) == "save" ? values : null; }
        finally { CompleteOverlay(completion, null); }
    }

    public void RefreshImportedMetadata()
    {
        _queue.RefreshImportedMetadata();
        CurrentDeck.RefreshImportedMetadata();
        IncomingDeck.RefreshImportedMetadata();
    }
}
