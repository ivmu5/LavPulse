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
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task? busy = (_trackEditorResult ?? _actionOverlayResult)?.Task;
#if LAVPULSE_OWNED_WORKSPACE
            busy ??= ActiveSharedOverlayCompletion;
#endif
            if (busy is null) break;
            await busy.WaitAsync(token);
        }
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = requests.Select(x => x.Initial).ToArray();
        int index = 0;
        InformationPage? editorPage = null;
        var count = MixerStyle.RoleLabel("", MixerTextRole.Body, MixerColor.Muted);
        count.VerticalTextAlignment = TextAlignment.Center;
        count.HorizontalTextAlignment = TextAlignment.Center;
        var cover = new Border { WidthRequest = 68, HeightRequest = 68,
            StrokeThickness = 0, VerticalOptions = LayoutOptions.Start,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 } };
        var artwork = new Image { Aspect = Aspect.AspectFill };
        cover.Content = artwork;
        var mainFields = new VerticalStackLayout { Spacing = 3 };
        var trackHeader = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        trackHeader.Add(cover); trackHeader.Add(mainFields, 1);
        var storage = MixerStyle.Button("О треке");
        storage.HorizontalOptions = LayoutOptions.Start;
        var storageSize = MixerStyle.RoleLabel("", MixerTextRole.Hint);
        storageSize.IsVisible = false;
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
            catch (Exception ex)
            {
                storageSize.Text = ex.Message;
                storageSize.IsVisible = true;
            }
        };
        var titleEditing = requests.Select(r => r.RecordingId is null && r.Proposal.TitleConflict).ToArray();
        var artistsEditing = requests.Select(r => r.RecordingId is null && (r.Proposal.ArtistConflict ||
            TrackCatalogText.AmbiguousCredits(r.Initial.Display.Artist))).ToArray();
        var versionEditing = new bool[requests.Count];
        var relationExpanded = new bool[requests.Count];
        var sourcesExpanded = requests.Select(r => r.RecordingId is null && r.Proposal.HasConflict).ToArray();
        var offsets = new double[requests.Count];
        var fields = new VerticalStackLayout { Spacing = 8 };
        var body = new VerticalStackLayout { Spacing = 8, Children = { trackHeader, fields } };
        var scroll = new ScrollView { Content = body };
        var previous = MixerStyle.Button("←");
        var next = MixerStyle.Button("→");
        SemanticProperties.SetDescription(previous, "Предыдущий трек");
        SemanticProperties.SetDescription(next, "Следующий трек");
        var nav = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6 };
        nav.Add(previous);
        nav.Add(count, 1);
        nav.Add(next, 2);
        var cancel = MixerStyle.Button("Отмена");
        var save = MixerStyle.Button(requests.Count == 1 ? "Сохранить" : "Сохранить все", primary: true);
        var footer = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        footer.Add(cancel);
        footer.Add(save, 1);
        View layout = scroll;
        if (requests.Count > 1)
        {
            var batch = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 6 };
            batch.Add(nav);
            batch.Add(scroll, row: 1);
            layout = batch;
        }

        void Preview()
        {
            save.IsEnabled = values.All(v => !string.IsNullOrWhiteSpace(v.Title) &&
                v.Versions.All(x => !string.IsNullOrWhiteSpace(x.Kind)));
        }

        void Refresh()
        {
            int active = index;
            var request = requests[active];
            var p = request.Proposal;
            count.Text = $"Трек {active + 1} из {requests.Count}";
            previous.IsEnabled = active > 0;
            next.IsEnabled = active + 1 < requests.Count;
            fields.Children.Clear();
            mainFields.Children.Clear();
            cover.Background = TrackCover.CreateGradient(Theme.Artwork, p.FileName);
            artwork.Source = null;
            storageSize.IsVisible = false;
            storage.IsVisible = request.File is not null;
            _ = LoadDetailsAsync(++detailGeneration, request);
            var tagged = TrackCatalogText.Parse(p.Suggested);
            var parsed = TrackCatalogText.Parse(p.Parsed);

            var titleSummary = MixerStyle.RoleLabel("", MixerTextRole.TrackTitle);
            titleSummary.LineBreakMode = LineBreakMode.WordWrap;
            titleSummary.MaxLines = -1;
            var titleEdit = MixerStyle.IconButton("player_edit.png", 38);
            SemanticProperties.SetDescription(titleEdit, "Редактировать название");
            var titleRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 4 };
            titleRow.Add(titleSummary);
            titleRow.Add(titleEdit, 1);
            mainFields.Add(titleRow);
            var artistSummary = MixerStyle.RoleLabel("", MixerTextRole.Body, MixerColor.Muted);
            var artistEdit = MixerStyle.IconButton("player_edit.png", 38);
            SemanticProperties.SetDescription(artistEdit, "Редактировать исполнителей");
            var artistRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 4 };
            artistRow.Add(artistSummary);
            artistRow.Add(artistEdit, 1);
            mainFields.Add(artistRow);
            mainFields.Add(storageSize);
            fields.Add(storage);

            var titleHost = new ContentView { IsVisible = titleEditing[active] };
            var artistHost = new ContentView { IsVisible = artistsEditing[active] };
            fields.Add(titleHost);
            fields.Add(artistHost);
            void UpdateArtistSummary() => ArtistCreditLinks.Set(artistSummary, values[active].Artists, Theme[MixerColor.Accent], ArtistRequested);
            UpdateArtistSummary();
            void UpdateTitleSummary() => titleSummary.Text = values[active].Display.Title;
            UpdateTitleSummary();

            void ShowTitleEditor()
            {
                titleHost.IsVisible = titleEditing[active];
                if (!titleHost.IsVisible || titleHost.Content is not null) return;
                var title = new InlineTokenEditor("Название композиции", values[active].Title,
                    TrackCatalogText.Suggestions(values[active].Title, tagged.Title, parsed.Title, p.TaggedTitle, p.Parsed.Title),
                    request.Initial.Title, showPreview: false);
                title.Changed += value =>
                {
                    values[active] = values[active] with { Title = value };
                    UpdateTitleSummary();
                    Preview();
                };
                titleHost.Content = title;
            }
            void ShowArtistEditor()
            {
                artistHost.IsVisible = artistsEditing[active];
                if (!artistHost.IsVisible || artistHost.Content is not null) return;
                var artistSection = new VerticalStackLayout { Spacing = 6 };
                artistHost.Content = artistSection;
                BuildCredits(artistSection, () => values[active].Artists, credits =>
                    { values[active] = values[active] with { Artists = credits }; UpdateArtistSummary(); Preview(); },
                    tagged.Artists.Concat(parsed.Artists).Select(c => c.Name).Append(p.TaggedArtist ?? "").Append(p.Parsed.Artist ?? "").ToArray(),
                    request.Initial.Artists);
            }
            titleEdit.Clicked += (_, _) => { titleEditing[active] = !titleEditing[active]; ShowTitleEditor(); };
            artistEdit.Clicked += (_, _) => { artistsEditing[active] = !artistsEditing[active]; ShowArtistEditor(); };
            ShowTitleEditor();
            ShowArtistEditor();

            string SourcesTitle() => p.HasConflict ? "Источники метаданных · отличаются" : "Источники метаданных";
            var sources = new MixerDisclosure(SourcesTitle(), () =>
            {
                var fromTags = MixerStyle.Button("Из тегов");
                fromTags.Clicked += (_, _) => ApplySource(tagged);
                var fromName = MixerStyle.Button("Из имени файла");
                fromName.Clicked += (_, _) => ApplySource(parsed);
                var original = new VerticalStackLayout { Spacing = 5 };
                original.Add(MixerStyle.RoleLabel(p.FileName, MixerTextRole.Hint));
                if (p.TaggedTitle is not null || p.TaggedArtist is not null)
                {
                    var tagText = new TrackDisplayMetadata(p.TaggedTitle ?? "Название не указано", p.TaggedArtist);
                    original.Add(MixerStyle.RoleLabel("Теги · " + Describe(tagText), MixerTextRole.Body));
                }
                else fromTags.IsEnabled = false;
                original.Add(MixerStyle.RoleLabel("Из имени файла · " + Describe(p.Parsed), MixerTextRole.Body));
                original.Add(MixerStyle.ActionRow(fromTags, fromName));
                return original;
            }, sourcesExpanded[active]);
            sources.ExpansionChanged += expanded => sourcesExpanded[active] = expanded;
            if (p.HasConflict && request.RecordingId is null) fields.Add(sources);

            var versionSection = new VerticalStackLayout { Spacing = 8 };
            string VersionsTitle() => values[active].Versions.Length > 0
                ? $"Версии и переработки · {values[active].Versions.Length}" : "Версии и переработки";
            MixerDisclosure? versions = null;
            var versionDisclosure = new MixerDisclosure(VersionsTitle(), () =>
            {
                BuildVersions();
                return versionSection;
            }, versionEditing[active]);
            versions = versionDisclosure;
            versionDisclosure.ExpansionChanged += expanded => versionEditing[active] = expanded;
            fields.Add(versionDisclosure);
            void BuildVersions()
            {
                versionSection.Children.Clear();
                for (int i = 0; i < values[active].Versions.Length; i++)
                {
                    int slot = i;
                    var version = values[active].Versions[slot];
                    var block = new VerticalStackLayout { Spacing = 5 };
                    var kind = StyledEntry(version.Kind, "Тип версии");
                    kind.TextChanged += (_, e) => ChangeVersion(slot, old => old with { Kind = e.NewTextValue ?? "" });
                    block.Add(kind);
                    var types = MixerStyle.Button("Выбрать тип ▾");
                    types.HorizontalOptions = LayoutOptions.Start;
                    types.Clicked += async (_, _) =>
                    {
                        var choices = TrackCatalogText.VersionKinds.Select(value =>
                            new ActionMenuOption(value, value, Selected: value == kind.Text)).ToArray();
                        if (await ChooseDropdownAsync(types, "Тип версии", choices) is { } choice &&
                            active == index && types.Parent is not null)
                            kind.Text = choice;
                    };
                    block.Add(types);
                    var detail = new InlineTokenEditor("Уточнение версии", version.Detail,
                        TrackCatalogText.Suggestions(version.Detail, tagged.Versions.FirstOrDefault()?.Detail, parsed.Versions.FirstOrDefault()?.Detail));
                    detail.Changed += value => ChangeVersion(slot, old => old with { Detail = value });
                    block.Add(detail);
                    var remixer = new VerticalStackLayout { Spacing = 5 };
                    block.Add(new MixerDisclosure("Авторы версии / ремикса", () =>
                    {
                        BuildCredits(remixer, () => values[active].Versions[slot].Artists,
                            credits => ChangeVersion(slot, old => old with { Artists = credits }),
                            [version.Detail, .. tagged.Versions.Select(x => x.Detail), .. parsed.Versions.Select(x => x.Detail)]);
                        return remixer;
                    }));
                    var remove = MixerStyle.Button("Удалить версию");
                    remove.HorizontalOptions = LayoutOptions.Start;
                    remove.Clicked += (_, _) =>
                    {
                        values[active] = values[active] with { Versions = values[active].Versions.Where((_, j) => j != slot).ToArray() };
                        UpdateVersionSummary();
                        BuildVersions();
                    };
                    block.Add(remove);
                    var border = new Border();
                    MixerStyle.StyleCard(border, block);
                    versionSection.Add(border);
                }
                var add = MixerStyle.Button("Добавить версию");
                add.HorizontalOptions = LayoutOptions.Start;
                add.Clicked += (_, _) =>
                {
                    values[active] = values[active] with { Versions = [.. values[active].Versions, new("Remix", "", [])] };
                    UpdateVersionSummary();
                    BuildVersions();
                };
                versionSection.Add(add);
            }
            void ChangeVersion(int slot, Func<RecordingVersionDraft, RecordingVersionDraft> change)
            {
                values[active] = values[active] with { Versions = values[active].Versions.Select((x, j) => j == slot ? change(x) : x).ToArray() };
                UpdateVersionSummary();
            }
            void UpdateVersionSummary()
            {
                if (versions is not null) versions.Title = VersionsTitle();
                UpdateTitleSummary();
                Preview();
            }

            var relation = new MixerDisclosure("Связь с композицией", () =>
            {
                var blocked = new HashSet<Guid>();
                if (request.RecordingId is { } ownId)
                {
                    var descendants = parents.Where(parent => parent.ParentId.HasValue).ToLookup(parent => parent.ParentId!.Value);
                    var pending = new Stack<Guid>();
                    pending.Push(ownId);
                    while (pending.TryPop(out var id))
                        if (blocked.Add(id))
                            foreach (var child in descendants[id]) pending.Push(child.Id);
                }
                var available = parents.Where(parent => !blocked.Contains(parent.Id)).ToArray();
                string[] labels = ["Автоматически по композиции", "Самостоятельный трек", .. available.Select(parent => parent.Label)];
                int parentIndex = values[active].ParentId is { } parentId ? Array.FindIndex(available, item => item.Id == parentId) : -1;
                int selected = values[active].AutoGroup ? 0 : parentIndex >= 0 ? parentIndex + 2 : 1;
                var picker = MixerStyle.Button(labels[selected]);
                MixerStyle.StyleMenuOption(picker);
                picker.Clicked += async (_, _) =>
                {
                    var options = labels.Select((label, slot) => new ActionMenuOption(slot.ToString(), label,
                        Selected: slot == selected)).ToArray();
                    var answer = await ChooseDropdownAsync(picker, "Связь композиции", options);
                    if (index != active || !int.TryParse(answer, out int choice) || (uint)choice >= (uint)labels.Length) return;
                    selected = choice;
                    picker.Text = labels[choice];
                    values[active] = values[active] with { AutoGroup = choice == 0, ParentId = choice >= 2 ? available[choice - 2].Id : null };
                };
                return picker;
            }, relationExpanded[active]);
            relation.ExpansionChanged += expanded => relationExpanded[active] = expanded;
            fields.Add(relation);
            if (sources.Parent is null) fields.Add(sources);
            Preview();

            void ApplySource(TrackCatalogDraft candidate)
            {
                var draft = values[active];
                values[active] = candidate with { ParentId = draft.ParentId, AutoGroup = draft.AutoGroup };
                if (active == index) Refresh();
            }
            static string Describe(TrackDisplayMetadata value) => string.IsNullOrWhiteSpace(value.Artist)
                ? value.Title : value.Artist + " — " + value.Title;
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
                storageSize.Text = $"Аудио · {Bytes(details.Storage.AudioBytes)}    Данные · {Bytes(details.Storage.DataBytes)}";
                storageSize.IsVisible = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        void BuildCredits(VerticalStackLayout host, Func<ArtistCreditDraft[]> read,
            Action<ArtistCreditDraft[]> write, string[] suggestions, ArtistCreditDraft[]? originalCredits = null)
        {
            host.Children.Clear();
            var credits = read();
            var known = credits.Length == 0 ? [] : knownArtists.Where(artist => suggestions.Any(value =>
                !string.IsNullOrWhiteSpace(value) && value.Contains(artist.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(artist => artist.Name).Take(20).ToArray();
            (string Id, string Caption)[] roles = [("Primary", "Основной исполнитель"), ("Featured", "Приглашённый исполнитель"),
                ("Remixer", "Автор ремикса"), ("Producer", "Продюсер"), ("Composer", "Композитор"), ("Lyricist", "Автор текста"),
                ("Other", "Другой участник")];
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
                var editor = new InlineTokenEditor("Имя исполнителя", credit.Name,
                    TrackCatalogText.Suggestions(credit.Name, [.. suggestions, .. known]),
                    originalCredits is { } originals && slot < originals.Length ? originals[slot].Name : credit.Name);
                editor.Changed += value => Modify(old => old with
                {
                    Name = value,
                    ArtistId = old.Name == value ? old.ArtistId : credit.Name == value ? credit.ArtistId :
                        originalCredits?.FirstOrDefault(original => original.Name == value)?.ArtistId
                });
                row.Add(editor);
                if (ArtistRequested is not null && !string.IsNullOrWhiteSpace(credit.Name))
                {
                    var link = MixerStyle.Button("К исполнителю");
                    link.HorizontalOptions = LayoutOptions.Start;
                    link.Clicked += async (_, _) =>
                    {
                        if (ArtistRequested is { } open && slot < read().Length) await open(read()[slot]);
                    };
                    row.Add(link);
                }
                string selectedRole = credit.Role;
                string RoleCaption() => (roles.FirstOrDefault(item => item.Id == selectedRole).Caption ?? selectedRole) + " ▾";
                var role = MixerStyle.Button(RoleCaption());
                MixerStyle.StyleMenuOption(role);
                role.Clicked += async (_, _) =>
                {
                    var options = roles.Select(item => new ActionMenuOption(item.Id, item.Caption, Selected: selectedRole == item.Id)).ToArray();
                    if (await ChooseDropdownAsync(role, "Роль", options) is not { } choice ||
                        role.Parent is null || slot >= read().Length) return;
                    selectedRole = choice;
                    role.Text = RoleCaption();
                    Modify(old => old with { Role = choice });
                };
                row.Add(role);
                var actions = new List<View>(3);
                var up = MixerStyle.Button("↑"); up.IsEnabled = slot > 0;
                SemanticProperties.SetDescription(up, "Поднять исполнителя");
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
                row.Add(MixerStyle.ActionRow([.. actions]));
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

        previous.Clicked += async (_, _) => { if (index > 0) await SelectTrackAsync(index - 1); };
        next.Clicked += async (_, _) => { if (index + 1 < requests.Count) await SelectTrackAsync(index + 1); };

        async Task SelectTrackAsync(int selected)
        {
            offsets[index] = scroll.ScrollY;
            index = selected;
            Refresh();
            if (scroll.ScrollY != offsets[selected]) await scroll.ScrollToAsync(0, offsets[selected], animated: false);
        }
        string? committedChoice = null;
        Task? savePending = null;
        var departure = new InformationDepartureGuard(
            () => editorPage is not null && ReferenceEquals(CurrentInformationPage, editorPage) &&
                ReferenceEquals(_trackEditorResult, completion),
            () => !token.IsCancellationRequested && TrackEditorDrafts.HasChanges(requests, values),
            async cancellation =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation);
                return await ConfirmDepartureActionAsync("Отменить изменения?", "Изменения в редакторе будут потеряны.",
                    "Отменить изменения", "Продолжить редактирование", linked.Token);
            });
        async Task RequestCloseEditorAsync()
        {
            if (editorPage is null || savePending is { IsCompleted: false }) return;
            // A cancelled import may still have a visible editor if cleanup failed.
            // Back/Cancel must remain usable; Save is disabled by CanSave.
            try { await CloseExactInformationPageAsync(editorPage); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        bool CanSave() => !token.IsCancellationRequested && !departure.IsPending && save.IsEnabled &&
            editorPage is not null && ReferenceEquals(CurrentInformationPage, editorPage) &&
            ReferenceEquals(_trackEditorResult, completion);
        async Task SaveEditorAsync()
        {
            try
            {
                if (editorPage is not null)
                    await CloseExactInformationPageAsync(editorPage, CanSave, () => committedChoice = "save", token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        cancel.Clicked += async (_, _) => await RequestCloseEditorAsync();
        save.Clicked += async (_, _) =>
        {
            if (!CanSave() || savePending is { IsCompleted: false }) return;
            savePending = SaveEditorAsync();
            await savePending;
        };
        Refresh();

        bool opened = false;
        editorPage = new InformationPage("Редактор трека", layout, () => _ = RequestCloseEditorAsync(), footer)
        {
            Departure = departure,
            OnClosed = () =>
            {
                if (ReferenceEquals(_trackEditorResult, completion)) _trackEditorResult = null;
                completion.TrySetResult(committedChoice);
                if (opened && editorPage?.ManagedBack is null) pageClosed?.Invoke();
            }
        };
        _trackEditorResult = completion;
        try
        {
            if (!await PushBrowsableInformationPageAsync(editorPage, token, () =>
            {
                opened = true;
                pageOpened?.Invoke();
            }))
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Не удалось открыть редактор метаданных. Повторите редактирование.");
            }
            return await completion.Task.WaitAsync(token) == "save" ? values : null;
        }
        finally
        {
            if (savePending is not null) await savePending;
            try
            {
                if (_informationHost.Children.Contains(editorPage))
                    await CancelInformationBranchAsync(editorPage);
            }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
            // Only detached candidates may release an unacknowledged result.
            // A still-visible cancelled editor can be dismissed by the close
            // command's cancellation recovery path or by window teardown.
            if (!_informationHost.Children.Contains(editorPage) &&
                ReferenceEquals(_trackEditorResult, completion))
            {
                _trackEditorResult = null;
                completion.TrySetResult(null);
            }
        }
    }

    public void RefreshImportedMetadata()
    {
        _queue.RefreshImportedMetadata();
        CurrentDeck.RefreshImportedMetadata();
        IncomingDeck.RefreshImportedMetadata();
    }
}
