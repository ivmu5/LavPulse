using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Catalog;

/// <summary>Normalized local catalog. Mutations build and validate a new snapshot before publication.</summary>
public static class TrackCatalog
{
    public static TrackCatalogDraft Draft(CatalogRecording record, IReadOnlyDictionary<Guid, CatalogArtist> artists)
    {
        ArtistCreditDraft[] Credits(CatalogCredit[] credits) => credits.Select(c =>
            new ArtistCreditDraft(artists[c.ArtistId].Name, c.JoinPhrase, c.Role, c.ArtistId)).ToArray();
        return new(record.Title, Credits(record.Artists),
            record.Versions.Select(v => new RecordingVersionDraft(v.Kind, v.Detail, Credits(v.Artists))).ToArray(),
            record.ParentId, record.AutomaticParent);
    }

    public static TrackCatalogSnapshot Apply(TrackCatalogSnapshot current,
        IReadOnlyList<(string Key, TrackCatalogDraft Draft)> edits)
    {
        var artists = current.Artists.ToDictionary(a => a.Id);
        var names = current.Artists.GroupBy(a => TrackCatalogText.Normalize(a.Name))
            .ToDictionary(g => g.Key, g => g.Select(a => a.Id).ToList(), StringComparer.Ordinal);
        var records = current.Recordings.ToDictionary(r => r.Id);
        var media = current.Recordings.Where(r => r.MediaKey is not null).ToDictionary(r => r.MediaKey!, r => r.Id, StringComparer.Ordinal);
        CatalogCredit[] Resolve(ArtistCreditDraft[] credits)
        {
            var result = new List<CatalogCredit>();
            foreach (var c in credits)
            {
                string name = c.Name.Trim();
                if (name.Length == 0) continue;
                string normalized = TrackCatalogText.Normalize(name);
                Guid id;
                if (c.ArtistId is { } selected && artists.TryGetValue(selected, out var existing) &&
                    TrackCatalogText.Normalize(existing.Name) == normalized) id = selected;
                else if (names.TryGetValue(normalized, out var matches) && matches.Count == 1) id = matches[0];
                else
                {
                    id = Guid.NewGuid();
                    artists.Add(id, new(id, name));
                    if (!names.TryGetValue(normalized, out matches)) names.Add(normalized, matches = []);
                    matches.Add(id);
                }
                result.Add(new(id, result.Count == 0 ? "" : c.JoinPhrase, c.Role));
            }
            return result.ToArray();
        }
        foreach (var (key, draft) in edits)
        {
            if (string.IsNullOrWhiteSpace(draft.Title)) throw new ArgumentException("Название не может быть пустым.");
            if (draft.Versions.Any(v => string.IsNullOrWhiteSpace(v.Kind))) throw new ArgumentException("Укажите тип версии.");
            var credits = Resolve(draft.Artists);
            var versions = draft.Versions.Select(v => new CatalogVersion(v.Kind.Trim(), v.Detail.Trim(), Resolve(v.Artists))).ToArray();
            Guid id = media.TryGetValue(key, out var old) ? old : Guid.NewGuid();
            // Keep the virtual root's ID when the original arrives, so its children remain connected.
            if (!media.ContainsKey(key) && IsOriginal(versions) && draft.AutoGroup && credits.Length > 0)
            {
                var virtuals = records.Values.Where(r => r.MediaKey is null && r.ParentId is null && IsOriginal(r.Versions) &&
                    SameWork(r, draft.Title, credits)).Take(2).ToArray();
                var originals = records.Values.Any(r => r.MediaKey is not null && r.ParentId is null &&
                    IsOriginal(r.Versions) && SameWork(r, draft.Title, credits));
                if (virtuals.Length == 1 && !originals) id = virtuals[0].Id;
            }
            records[id] = new(id, key, draft.Title.Trim(), credits, versions, draft.ParentId, draft.AutoGroup);
            media[key] = id;
        }

        // Reject an explicitly requested cycle before automatic regrouping can hide it.
        Validate(new TrackCatalogSnapshot(artists.Values.ToArray(), records.Values.ToArray()));

        // Recompute automatic links only. Explicit parent choices and manual roots are preserved.
        var roots = records.Values.Where(r => r.ParentId is null || r.AutomaticParent && IsOriginal(r.Versions))
            .Where(r => IsOriginal(r.Versions) && r.Artists.Length > 0)
            .GroupBy(WorkKey).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var r in records.Values.ToArray())
        {
            if (!r.AutomaticParent || r.MediaKey is null) continue;
            Guid? parent = null;
            if (!IsOriginal(r.Versions) && r.Artists.Length > 0)
            {
                string key = WorkKey(r);
                if (!roots.TryGetValue(key, out var candidates)) roots.Add(key, candidates = []);
                var real = candidates.Where(c => c.MediaKey is not null && c.Id != r.Id).Take(2).ToArray();
                var virtuals = candidates.Where(c => c.MediaKey is null).Take(2).ToArray();
                if (real.Length == 1) parent = real[0].Id;
                else if (virtuals.Length == 1) parent = virtuals[0].Id;
                else if (virtuals.Length == 0)
                {
                    var root = new CatalogRecording(Guid.NewGuid(), null, r.Title, r.Artists, [], null);
                    records.Add(root.Id, root);
                    candidates.Add(root);
                    parent = root.Id;
                }
            }
            records[r.Id] = r with { ParentId = parent };
        }
        // Remove unused virtual groups; referenced virtual originals remain.
        var used = records.Values.Where(r => r.ParentId.HasValue).Select(r => r.ParentId!.Value).ToHashSet();
        foreach (var r in records.Values.Where(r => r.MediaKey is null && !used.Contains(r.Id)).ToArray())
            records.Remove(r.Id);
        var snapshot = new TrackCatalogSnapshot(artists.Values.ToArray(), records.Values.ToArray());
        Validate(snapshot);
        return snapshot;
    }

    public static TrackCatalogSnapshot Remove(TrackCatalogSnapshot current, string key)
    {
        var removed = current.Recordings.FirstOrDefault(r => r.MediaKey == key);
        if (removed is null) return current;
        bool hasChildren = current.Recordings.Any(r => r.ParentId == removed.Id);
        var records = current.Recordings.Where(r => r.Id != removed.Id || hasChildren)
            .Select(r => r.Id == removed.Id ? r with { MediaKey = null } : r).ToArray();
        return current with { Recordings = records };
    }

    private static bool IsOriginal(CatalogVersion[] versions) => versions.Length == 0 ||
        versions.All(v => v.Kind.Equals("Original Mix", StringComparison.OrdinalIgnoreCase));

    private static bool SameWork(CatalogRecording r, string title, CatalogCredit[] credits) =>
        WorkKey(r) == WorkKey(r with { Title = title, Artists = credits });

    private static string WorkKey(CatalogRecording r) => TrackCatalogText.Normalize(r.Title) + "\0" +
        string.Join(",", r.Artists.Select(a => a.ArtistId.ToString("N")).Distinct().Order(StringComparer.Ordinal));

    public static void Validate(TrackCatalogSnapshot snapshot)
    {
        if (snapshot.Artists is null || snapshot.Recordings is null ||
            snapshot.Artists.Any(a => a is null || a.Id == Guid.Empty || string.IsNullOrWhiteSpace(a.Name)) ||
            snapshot.Recordings.Any(r => r is null || r.Id == Guid.Empty || r.Artists is null || r.Versions is null ||
                r.Versions.Any(v => v is null || string.IsNullOrWhiteSpace(v.Kind) || v.Detail is null || v.Artists is null)))
            throw new InvalidDataException("Некорректная структура каталога.");
        if (snapshot.Artists.Select(a => a.Id).Distinct().Count() != snapshot.Artists.Length ||
            snapshot.Recordings.Select(r => r.Id).Distinct().Count() != snapshot.Recordings.Length)
            throw new InvalidDataException("Дублирующиеся идентификаторы каталога.");
        var artists = snapshot.Artists.ToDictionary(a => a.Id);
        var records = snapshot.Recordings.ToDictionary(r => r.Id);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<Guid>();
        foreach (var r in records.Values)
        {
            if (string.IsNullOrWhiteSpace(r.Title) || (r.MediaKey is not null &&
                    (!ValidMediaKey(r.MediaKey) || !keys.Add(r.MediaKey))) ||
                r.Artists.Concat(r.Versions.SelectMany(v => v.Artists)).Any(c => c is null ||
                    c.JoinPhrase is null || c.Role is null || !artists.ContainsKey(c.ArtistId)))
                throw new InvalidDataException("Некорректная запись каталога.");
            var chain = new HashSet<Guid>();
            CatalogRecording cursor = r;
            while (!finished.Contains(cursor.Id))
            {
                if (!chain.Add(cursor.Id)) throw new InvalidDataException("Связи треков образуют цикл.");
                if (cursor.ParentId is not { } parent) break;
                if (!records.TryGetValue(parent, out var next)) throw new InvalidDataException("Родительская запись отсутствует.");
                cursor = next;
            }
            finished.UnionWith(chain);
        }
    }

    private static bool ValidMediaKey(string key) => key.Length > 64 && key[64] == '.' &&
        key[..64].All(char.IsAsciiHexDigitUpper) && key == Path.GetFileName(key) &&
        TrackFile.IsKnownAudio(key) && TrackFile.StorageExtension(key) == key[64..];

    public static CatalogTreeNode[] Tree(TrackCatalogSnapshot snapshot, IReadOnlyDictionary<string, TrackFile> files)
    {
        var artists = snapshot.Artists.ToDictionary(a => a.Id);
        var children = snapshot.Recordings.Where(r => r.ParentId.HasValue).ToLookup(r => r.ParentId!.Value);
        // Iterative postorder avoids stack overflow even for unusually deep imported trees.
        var nodes = new Dictionary<Guid, CatalogTreeNode?>();
        var roots = snapshot.Recordings.Where(r => r.ParentId is null).ToArray();
        var work = new Stack<(CatalogRecording Record, bool Visited)>();
        foreach (var root in roots) work.Push((root, false));
        while (work.TryPop(out var item))
        {
            var r = item.Record;
            if (!item.Visited)
            {
                work.Push((r, true));
                foreach (var child in children[r.Id]) work.Push((child, false));
                continue;
            }
            var descendants = children[r.Id].Select(c => nodes[c.Id]).OfType<CatalogTreeNode>()
                .OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
            TrackFile? file = r.MediaKey is { } key && files.TryGetValue(key, out var found) ? found : null;
            var display = Draft(r, artists).Display;
            nodes[r.Id] = file is null && descendants.Length == 0 ? null : new(r.Id, display.Title, display.Artist, file, descendants)
            {
                Credits = r.Artists.Concat(r.Versions.SelectMany(v => v.Artists)).Select(c => artists[c.ArtistId]).DistinctBy(a => a.Id).ToArray()
            };
        }
        return roots.Select(r => nodes[r.Id]).OfType<CatalogTreeNode>()
            .OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
