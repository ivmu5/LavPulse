using System.Text;
using System.Text.RegularExpressions;

namespace Laveyana.Audio.Playback;

public sealed record ArtistCreditDraft(string Name, string JoinPhrase = "", string Role = "Primary", Guid? ArtistId = null);
public sealed record RecordingVersionDraft(string Kind, string Detail, ArtistCreditDraft[] Artists);
public sealed record TrackCatalogDraft(string Title, ArtistCreditDraft[] Artists, RecordingVersionDraft[] Versions,
    Guid? ParentId = null, bool AutoGroup = true)
{
    public TrackDisplayMetadata Display => new(Title.Trim() + (Versions.Length == 0 ? "" :
        " (" + string.Join(") (", Versions.Select(v => TrackCatalogText.VersionText(v))) + ")"),
        TrackCatalogText.CreditText(Artists) is { Length: > 0 } credits ? credits : null);
}

public sealed record CatalogArtist(Guid Id, string Name);
public sealed record CatalogCredit(Guid ArtistId, string JoinPhrase, string Role);
public sealed record CatalogVersion(string Kind, string Detail, CatalogCredit[] Artists);
public sealed record CatalogRecording(Guid Id, string? MediaKey, string Title, CatalogCredit[] Artists,
    CatalogVersion[] Versions, Guid? ParentId, bool AutomaticParent = true);
public sealed record TrackCatalogSnapshot(CatalogArtist[] Artists, CatalogRecording[] Recordings)
{
    public static TrackCatalogSnapshot Empty { get; } = new([], []);
}
public sealed record TrackParentOption(Guid Id, string Label, Guid? ParentId = null);
public sealed record TrackEditorRequest(TrackImportMetadataProposal Proposal, TrackCatalogDraft Initial,
    Guid? RecordingId = null)
{
    public TrackFile? File { get; init; }
}
public sealed record CatalogTreeNode(Guid Id, string Title, string? Artist, TrackFile? File, CatalogTreeNode[] Children)
{
    public CatalogArtist[] Credits { get; init; } = [];
}

public static class TrackCatalogText
{
    public static IReadOnlyList<string> VersionKinds { get; } = Array.AsReadOnly(new[]
    {
        "Original Mix", "Extended Mix", "Radio Edit", "Club Mix", "VIP Mix", "Dub Mix", "Remix",
        "Bootleg", "Mashup", "Instrumental", "Acapella", "Live", "Acoustic", "Remaster", "Edit",
        "Sped Up", "Slowed", "Cover", "Mix"
    });

    private static readonly Regex Feature = new(@"\s+(feat\.?|ft\.?|featuring|vs\.?)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string Normalize(string value) => string.Join(" ", value.Normalize(NormalizationForm.FormC)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static ArtistCreditDraft[] SplitCredits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        // Ampersands, commas and slashes may be part of a band's name. Never split them blindly.
        var parts = Feature.Split(value.Trim());
        var result = new List<ArtistCreditDraft> { new(parts[0].Trim()) };
        for (int i = 1; i + 1 < parts.Length; i += 2)
            if (!string.IsNullOrWhiteSpace(parts[i + 1]))
                result.Add(new(parts[i + 1].Trim(), " " + parts[i] + " ",
                    parts[i].StartsWith("vs", StringComparison.OrdinalIgnoreCase) ? "Primary" : "Featured"));
        return result.ToArray();
    }

    public static ArtistCreditDraft[] SplitAmbiguousCredits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var parts = Regex.Split(value.Trim(), @"(\s+&\s+|\s+/\s+|,\s+|\s+[x×]\s+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        var result = new List<ArtistCreditDraft> { new(parts[0].Trim()) };
        for (int i = 1; i + 1 < parts.Length; i += 2)
            if (!string.IsNullOrWhiteSpace(parts[i + 1])) result.Add(new(parts[i + 1].Trim(), parts[i]));
        return result.ToArray();
    }

    public static bool AmbiguousCredits(string? value) => value is not null &&
        (value.Contains(" & ", StringComparison.Ordinal) || value.Contains(" / ", StringComparison.Ordinal) ||
        value.Contains(", ", StringComparison.Ordinal) || value.Contains(" x ", StringComparison.OrdinalIgnoreCase) || value.Contains(" × ", StringComparison.Ordinal));

    public static string CreditText(IEnumerable<ArtistCreditDraft> credits)
    {
        var result = new StringBuilder();
        foreach (var credit in credits)
        {
            if (string.IsNullOrWhiteSpace(credit.Name)) continue;
            if (result.Length > 0) result.Append(string.IsNullOrWhiteSpace(credit.JoinPhrase) ? ", " : credit.JoinPhrase);
            result.Append(credit.Name.Trim());
        }
        return result.ToString();
    }

    public static string VersionText(RecordingVersionDraft version) =>
        string.Join(" ", new[] { version.Detail.Trim(), CreditText(version.Artists), version.Kind.Trim() }
            .Where(s => s.Length > 0));

    public static TrackCatalogDraft Parse(TrackDisplayMetadata display)
    {
        string title = display.Title.Trim();
        var versions = new List<RecordingVersionDraft>();
        // Recognize only terminal, balanced, explicitly labelled version suffixes.
        while (title.Length > 2)
        {
            bool bracketed = title[^1] is ')' or ']';
            int start;
            string suffix;
            if (bracketed)
            {
                char opening = title[^1] == ')' ? '(' : '[';
                start = title.LastIndexOf(opening);
                if (start <= 0) break;
                suffix = title[(start + 1)..^1].Trim();
            }
            else
            {
                start = Math.Max(title.LastIndexOf(" - ", StringComparison.Ordinal),
                    Math.Max(title.LastIndexOf(" – ", StringComparison.Ordinal), title.LastIndexOf(" — ", StringComparison.Ordinal)));
                if (start <= 0) break;
                suffix = title[(start + 3)..].Trim();
            }
            string? kind = VersionKinds.FirstOrDefault(k => suffix.Equals(k, StringComparison.OrdinalIgnoreCase));
            kind ??= VersionKinds.FirstOrDefault(k => suffix.EndsWith(" " + k, StringComparison.OrdinalIgnoreCase));
            if (kind is null || string.IsNullOrWhiteSpace(title[..start])) break;
            string detail = suffix[..(suffix.Length - kind.Length)].Trim();
            // The name preceding Remix is only a suggestion; do not silently assign a new artist role.
            versions.Insert(0, new(kind, detail, []));
            title = title[..start].TrimEnd();
        }
        return new(title, SplitCredits(display.Artist), versions.ToArray());
    }

    public static string[] Suggestions(string? preferred, params string?[] sources)
    {
        // Rank whole values and repeated source agreement before fragments and individual words.
        var candidates = new Dictionary<string, (string Text, int Score, int Order)>(StringComparer.Ordinal);
        int order = 0;
        void Add(string? value, int score)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string text = value.Trim(), key = Normalize(text);
            if (candidates.TryGetValue(key, out var previous))
                candidates[key] = (previous.Text, previous.Score + score, previous.Order);
            else candidates.Add(key, (text, score, order++));
        }
        Add(preferred, 120);
        foreach (var source in sources) Add(source, 80);
        foreach (var source in sources.Prepend(preferred))
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            foreach (var credit in SplitCredits(source).SelectMany(c => SplitAmbiguousCredits(c.Name))) Add(credit.Name, 20);
            foreach (string word in source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)) Add(word, 5);
        }
        return candidates.Values.OrderByDescending(c => c.Score).ThenBy(c => c.Order).Take(100).Select(c => c.Text).ToArray();
    }
}
