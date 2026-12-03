using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    public async Task<TrackCatalogDraft[]?> ReviewTrackCatalogAsync(IReadOnlyList<TrackEditorRequest> requests,
        IReadOnlyList<TrackParentOption> parents, IReadOnlyList<CatalogArtist> knownArtists, CancellationToken token,
        Action? pageOpened = null, Action? pageClosed = null)
    {
        if (requests.Count == 0) return [];
        while ((_trackEditorResult ?? _actionOverlayResult) is { } busy) await busy.Task.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = requests.Select(x => x.Initial).ToArray();
        int index = 0;
        InformationPage? editorPage = null;
        var count = MixerStyle.Label("", 12, MixerColor.Muted);
        var cover = new Border { WidthRequest = 88, HeightRequest = 88,
            StrokeThickness = 0, VerticalOptions = LayoutOptions.Start,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 } };
        var artwork = new Image { Aspect = Aspect.AspectFill };
        cover.Content = artwork;
        var mainFields = new VerticalStackLayout { Spacing = 9 };
        var trackHeader = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        trackHeader.Add(cover); trackHeader.Add(mainFields, 1);
        var storage = MixerStyle.Button("Информация о треке");
        storage.HorizontalOptions = LayoutOptions.Start; storage.FontSize = 12;
        int detailGeneration = 0;
        storage.Clicked += async (_, _) =>
        {
            if (requests[index].File is not { } trackFile) return;
            try
            {
                if (TrackInformationRequested is { } open)
                {
                    await open(trackFile);
                    return;
                }
                if (TrackDetailsRequested is not { } load) return;
                var details = await load(trackFile, token);
                if (!ReferenceEquals(requests[index].File, trackFile) || !ReferenceEquals(_trackEditorResult, completion) || !ReferenceEquals(CurrentInformationPage, editorPage)) return;
                await ShowStorageReportAsync(details.Storage, token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { storage.Text = ex.Message; }
        };
        var titleEditing = requests.Select(r => r.RecordingId is null && r.Proposal.TitleConflict).ToArray();
        var artistsEditing = requests.Select(r => r.RecordingId is null && (r.Proposal.ArtistConflict ||
            TrackCatalogText.AmbiguousCredits(r.Initial.Display.Artist))).ToArray();
        var fields = new VerticalStackLayout { Spacing = 12 };
        var file = MixerStyle.Label("", 12, MixerColor.Muted);
        var source = MixerStyle.Label("", 12, MixerColor.Muted);
        var body = new VerticalStackLayout { Spacing = 9, Children = { trackHeader, fields, file, source } };
        var scroll = new ScrollView { Content = body };
        var previous = MixerStyle.Button("Назад");
        var next = MixerStyle.Button("Далее");
        var reset = MixerStyle.Button("Из тегов");
        var fromName = MixerStyle.Button("Из имени");
        var nav = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 4 };
        nav.Add(previous); nav.Add(next, 1); nav.Add(reset, 2); nav.Add(fromName, 3);
        var cancel = MixerStyle.Button("Отмена");
        var save = MixerStyle.Button(requests.Count == 1 ? "Сохранить" : "Сохранить все", primary: true);
        var footer = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        footer.Add(cancel); footer.Add(save, 1);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], RowSpacing = 8 };
        layout.Add(count);
        layout.Add(scroll, row: 1); layout.Add(nav, row: 2); layout.Add(footer, row: 3);

        void Preview()
        {
            save.IsEnabled = values.All(v => !string.IsNullOrWhiteSpace(v.Title) &&
                v.Versions.All(x => !string.IsNullOrWhiteSpace(x.Kind)));
        }

        void Refresh()
        {
            var request = requests[index];
            var p = request.Proposal;
            count.Text = $"{index + 1} / {requests.Count}";
            file.Text = "Файл: " + p.FileName;
            source.Text = "Теги: " + (p.TaggedArtist ?? "") + " — " + (p.TaggedTitle ?? "не указано");
            previous.IsEnabled = index > 0; next.IsEnabled = index + 1 < requests.Count;
            fields.Children.Clear();
            mainFields.Children.Clear();
            cover.Background = TrackCover.CreateGradient(Theme.Artwork, p.FileName);
            artwork.Source = null;
            storage.Text = "Информация о треке";
            storage.IsVisible = request.File is not null;
            _ = LoadDetailsAsync(++detailGeneration, request);
            var tagged = TrackCatalogText.Parse(p.Suggested);
            var parsed = TrackCatalogText.Parse(p.Parsed);
            var titleSummary = MixerStyle.Label(values[index].Title, 20, bold: true);
            titleSummary.LineBreakMode = LineBreakMode.WordWrap;
            var titleEdit = MixerStyle.IconButton("player_edit.png", 34);
            var titleRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 4 };
            titleRow.Add(titleSummary); titleRow.Add(titleEdit, 1);
            mainFields.Add(titleRow);
            var title = new InlineTokenEditor("Название композиции", values[index].Title,
                TrackCatalogText.Suggestions(values[index].Title, tagged.Title, parsed.Title, p.TaggedTitle, p.Parsed.Title),
                request.Initial.Title);
            title.IsVisible = titleEditing[index];
            titleSummary.IsVisible = !titleEditing[index];
            titleEdit.Clicked += (_, _) =>
            {
                titleEditing[index] = !titleEditing[index]; title.IsVisible = titleEditing[index];
                titleSummary.IsVisible = !titleEditing[index]; titleSummary.Text = values[index].Title;
            };
            title.Changed += value => { values[index] = values[index] with { Title = value }; titleSummary.Text = value; Preview(); };
            mainFields.Add(title);

            var artistSummary = MixerStyle.Label("", 14, MixerColor.Muted);
            artistSummary.LineBreakMode = LineBreakMode.WordWrap;
            var artistEdit = MixerStyle.IconButton("player_edit.png", 34);
            var artistRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 4 };
            artistRow.Add(artistSummary); artistRow.Add(artistEdit, 1);
            mainFields.Add(artistRow);
            var artistSection = new VerticalStackLayout { Spacing = 7, IsVisible = artistsEditing[index] };
            mainFields.Add(artistSection);
            mainFields.Add(storage);
            void UpdateArtistSummary() => ArtistCreditLinks.Set(artistSummary, values[index].Artists, Theme[MixerColor.Accent], ArtistRequested);
            UpdateArtistSummary();
            artistSummary.IsVisible = !artistsEditing[index];
            artistEdit.Clicked += (_, _) =>
            {
                artistsEditing[index] = !artistsEditing[index];
                artistSection.IsVisible = artistsEditing[index]; artistSummary.IsVisible = !artistsEditing[index];
                UpdateArtistSummary();
            };
            BuildCredits(artistSection, () => values[index].Artists, credits =>
                { values[index] = values[index] with { Artists = credits }; UpdateArtistSummary(); Preview(); },
                tagged.Artists.Concat(parsed.Artists).Select(c => c.Name).Append(p.TaggedArtist ?? "").Append(p.Parsed.Artist ?? "").ToArray(),
                request.Initial.Artists);
            if (TrackCatalogText.AmbiguousCredits(p.Suggested.Artist) || TrackCatalogText.AmbiguousCredits(p.Parsed.Artist))
                artistSection.Add(MixerStyle.Label("При необходимости разделите совместных исполнителей.", 12, MixerColor.Muted));

            fields.Add(MixerStyle.Label("Версии и переработки", 16, bold: true));
            var versionSection = new VerticalStackLayout { Spacing = 8 };
            fields.Add(versionSection);
            void BuildVersions()
            {
                versionSection.Children.Clear();
                for (int i = 0; i < values[index].Versions.Length; i++)
                {
                    int v = i;
                    var version = values[index].Versions[v];
                    var block = new VerticalStackLayout { Spacing = 5 };
                    var kind = StyledEntry(version.Kind, "Тип версии");
                    kind.TextChanged += (_, e) => ChangeVersion(v, old => old with { Kind = e.NewTextValue ?? "" });
                    block.Add(kind);
                    var types = new HorizontalStackLayout { Spacing = 4 };
                    foreach (var type in TrackCatalogText.VersionKinds)
                    {
                        var button = MixerStyle.Button(type); button.FontSize = 11;
                        button.Clicked += (_, _) => kind.Text = type; types.Add(button);
                    }
                    block.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = types });
                    var detail = new InlineTokenEditor("Уточнение версии", version.Detail,
                        TrackCatalogText.Suggestions(version.Detail, tagged.Versions.FirstOrDefault()?.Detail, parsed.Versions.FirstOrDefault()?.Detail));
                    detail.Changed += value => ChangeVersion(v, old => old with { Detail = value });
                    block.Add(detail);
                    var remixer = new VerticalStackLayout { Spacing = 5 };
                    block.Add(MixerStyle.Label("Авторы версии / ремикса", 12, MixerColor.Muted));
                    block.Add(remixer);
                    BuildCredits(remixer, () => values[index].Versions[v].Artists,
                        credits => ChangeVersion(v, old => old with { Artists = credits }),
                        [version.Detail, .. tagged.Versions.Select(x => x.Detail), .. parsed.Versions.Select(x => x.Detail)]);
                    var remove = MixerStyle.Button("Удалить версию");
                    remove.Clicked += (_, _) =>
                    {
                        values[index] = values[index] with { Versions = values[index].Versions.Where((_, j) => j != v).ToArray() };
                        BuildVersions(); Preview();
                    };
                    block.Add(remove);
                    var border = new Border(); MixerStyle.StyleCard(border, block); versionSection.Add(border);
                }
                var add = MixerStyle.Button("Добавить версию");
                add.Clicked += (_, _) =>
                {
                    values[index] = values[index] with { Versions = [.. values[index].Versions, new("Remix", "", [])] };
                    BuildVersions(); Preview();
                };
                versionSection.Add(add);
            }
            void ChangeVersion(int v, Func<RecordingVersionDraft, RecordingVersionDraft> change)
            {
                values[index] = values[index] with { Versions = values[index].Versions.Select((x, j) => j == v ? change(x) : x).ToArray() };
                Preview();
            }
            BuildVersions();

            fields.Add(MixerStyle.Label("Родительская запись", 16, bold: true));
            var blocked = new HashSet<Guid>();
            if (request.RecordingId is { } ownId)
            {
                var descendants = parents.Where(p => p.ParentId.HasValue).ToLookup(p => p.ParentId!.Value);
                var pending = new Stack<Guid>();
                pending.Push(ownId);
                while (pending.TryPop(out var id))
                    if (blocked.Add(id))
                        foreach (var child in descendants[id]) pending.Push(child.Id);
            }
            var available = parents.Where(p => !blocked.Contains(p.Id)).ToArray();
            string[] parentLabels = ["Автоматически по композиции", "Самостоятельный трек", .. available.Select(p => p.Label)];
            int parentIndex = values[index].ParentId is { } parentId ? Array.FindIndex(available, a => a.Id == parentId) : -1;
            int selected = values[index].AutoGroup ? 0 : parentIndex >= 0 ? parentIndex + 2 : 1;
            var picker = MixerStyle.Button(parentLabels[selected]);
            MixerStyle.StyleMenuOption(picker);
            picker.Clicked += async (_, _) =>
            {
                int editingIndex = index;
                var options = parentLabels.Select((label, slot) => new ActionMenuOption(slot.ToString(), label,
                    Selected: slot == selected)).ToArray();
                var answer = await ChooseDropdownAsync(picker, "Связь композиции", options);
                if (index != editingIndex || !int.TryParse(answer, out int choice) || (uint)choice >= (uint)parentLabels.Length) return;
                selected = choice;
                picker.Text = parentLabels[choice];
                values[index] = values[index] with { AutoGroup = choice == 0, ParentId = choice >= 2 ? available[choice - 2].Id : null };
            };
            fields.Add(picker);
            fields.Add(MixerStyle.Label("Если оригинала нет, версии автоматически образуют виртуальную композицию. Для другой записи выберите родителя вручную.", 12, MixerColor.Muted));
            Preview();
        }

        async Task LoadDetailsAsync(int generation, TrackEditorRequest request)
        {
            if (TrackDetailsRequested is not { } load || request.File is not { } track) return;
            try
            {
                var details = await load(track, token);
                if (token.IsCancellationRequested || generation != detailGeneration || completion.Task.IsCompleted) return;
                artwork.Source = TrackCover.FromArtwork(details.Artwork);
                if (!details.Artwork.IsEmpty) cover.Background = null;
                storage.Text = $"Аудио: {Bytes(details.Storage.AudioBytes)} · Данные: {Bytes(details.Storage.DataBytes)}";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        void BuildCredits(VerticalStackLayout host, Func<ArtistCreditDraft[]> read,
            Action<ArtistCreditDraft[]> write, string[] suggestions, ArtistCreditDraft[]? originalCredits = null)
        {
            host.Children.Clear();
            var credits = read();
            for (int i = 0; i < credits.Length; i++)
            {
                int slot = i;
                var credit = credits[slot];
                var row = new VerticalStackLayout { Spacing = 4 };
                if (slot > 0)
                {
                    var join = StyledEntry(credit.JoinPhrase, "Разделитель, например feat. или &");
                    join.TextChanged += (_, e) => Modify(old => old with { JoinPhrase = e.NewTextValue ?? "" });
                    row.Add(join);
                }
                var known = knownArtists.Where(a => suggestions.Any(s => !string.IsNullOrWhiteSpace(s) &&
                    s.Contains(a.Name, StringComparison.OrdinalIgnoreCase))).Select(a => a.Name).Take(20);
                var editor = new InlineTokenEditor("Имя исполнителя", credit.Name,
                    TrackCatalogText.Suggestions(credit.Name, [.. suggestions, .. known]),
                    originalCredits is { } originals && slot < originals.Length ? originals[slot].Name : credit.Name);
                editor.Changed += value => Modify(old => old with { Name = value,
                    ArtistId = string.Equals(old.Name, value, StringComparison.Ordinal) ? old.ArtistId : null });
                row.Add(editor);
                if (ArtistRequested is not null && !string.IsNullOrWhiteSpace(credit.Name))
                {
                    var link = MixerStyle.Label("Открыть исполнителя", 12, MixerColor.Accent);
                    var tap = new TapGestureRecognizer();
                    tap.Tapped += async (_, _) => { if (ArtistRequested is { } open && slot < read().Length) await open(read()[slot]); };
                    link.GestureRecognizers.Add(tap); row.Add(link);
                }
                string[] roles = ["Primary", "Featured", "Remixer", "Producer", "Composer", "Lyricist", "Other"];
                var role = MixerStyle.Button(roles.Contains(credit.Role) ? credit.Role : roles[0]);
                role.Clicked += async (_, _) =>
                {
                    var options = roles.Select(value => new ActionMenuOption(value, value, Selected: role.Text == value)).ToArray();
                    if (await ChooseDropdownAsync(role, "Роль", options) is not { } choice ||
                        role.Parent is null || slot >= read().Length) return;
                    role.Text = choice;
                    Modify(old => old with { Role = choice });
                };
                row.Add(role);
                var actions = new HorizontalStackLayout { Spacing = 5 };
                var up = MixerStyle.Button("↑"); up.IsEnabled = slot > 0;
                up.Clicked += (_, _) => { var a = read().ToArray(); (a[slot - 1], a[slot]) = (a[slot], a[slot - 1]); write(a); BuildCredits(host, read, write, suggestions, originalCredits); };
                var del = MixerStyle.Button("Удалить");
                del.Clicked += (_, _) => { write(read().Where((_, j) => j != slot).ToArray()); BuildCredits(host, read, write, suggestions, originalCredits); };
                actions.Add(up); actions.Add(del);
                if (TrackCatalogText.AmbiguousCredits(credit.Name))
                {
                    var split = MixerStyle.Button("Разделить");
                    split.Clicked += (_, _) =>
                    {
                        var original = read();
                        var parts = TrackCatalogText.SplitAmbiguousCredits(original[slot].Name);
                        if (parts.Length < 2) return;
                        parts[0] = parts[0] with { JoinPhrase = original[slot].JoinPhrase, Role = original[slot].Role };
                        write([.. original.Take(slot), .. parts, .. original.Skip(slot + 1)]);
                        BuildCredits(host, read, write, suggestions, originalCredits);
                    };
                    actions.Add(split);
                }
                row.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = actions });
                var card = new Border(); MixerStyle.StyleCard(card, row); host.Add(card);
                void Modify(Func<ArtistCreditDraft, ArtistCreditDraft> change) =>
                    write(read().Select((x, j) => j == slot ? change(x) : x).ToArray());
            }
            var add = MixerStyle.Button("Добавить исполнителя");
            add.Clicked += (_, _) => { write([.. read(), new("", ", ")]); BuildCredits(host, read, write, suggestions, originalCredits); };
            host.Add(add);
        }

        static Entry StyledEntry(string value, string placeholder)
        {
            var entry = new Entry { Text = value, Placeholder = placeholder };
            MixerStyle.StyleEntry(entry); return entry;
        }

        previous.Clicked += (_, _) => { if (index > 0) { index--; Refresh(); } };
        next.Clicked += (_, _) => { if (index + 1 < requests.Count) { index++; Refresh(); } };
        reset.Clicked += (_, _) => { values[index] = TrackCatalogText.Parse(requests[index].Proposal.Suggested); Refresh(); };
        fromName.Clicked += (_, _) => { values[index] = TrackCatalogText.Parse(requests[index].Proposal.Parsed); Refresh(); };
        void FinishEditor(string? choice)
        {
            if (!ReferenceEquals(_trackEditorResult, completion)) return;
            // Resolve before removing the page so its close callback cannot overwrite Save.
            completion.TrySetResult(choice);
            while (editorPage is not null && _informationHost.Children.Contains(editorPage))
            {
                if (!TryCloseInformationPage()) break;
            }
        }
        cancel.Clicked += (_, _) => FinishEditor(null);
        save.Clicked += (_, _) => FinishEditor("save");
        Refresh();

        editorPage = new InformationPage("Редактор трека", layout, () => FinishEditor(null))
        {
            OnClosed = () =>
            {
                if (ReferenceEquals(_trackEditorResult, completion)) _trackEditorResult = null;
                completion.TrySetResult(null);
            }
        };
        _trackEditorResult = completion;
        try
        {
            PushInformationPage(editorPage);
            pageOpened?.Invoke();
            return await completion.Task.WaitAsync(token) == "save" ? values : null;
        }
        finally
        {
            FinishEditor(null);
            if (ReferenceEquals(_trackEditorResult, completion)) _trackEditorResult = null;
            pageClosed?.Invoke();
        }
    }

    public void RefreshImportedMetadata()
    {
        _queue.RefreshImportedMetadata();
        CurrentDeck.RefreshImportedMetadata();
        IncomingDeck.RefreshImportedMetadata();
    }
}
