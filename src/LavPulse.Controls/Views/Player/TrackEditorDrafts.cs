using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal static class TrackEditorDrafts
{
    public static bool HasChanges(IReadOnlyList<TrackEditorRequest> requests, IReadOnlyList<TrackCatalogDraft> drafts)
    {
        for (int i = 0; i < drafts.Count; i++)
            if (!SameFields(requests[i].Initial, drafts[i])) return true;
        return false;
    }

    private static bool SameFields(TrackCatalogDraft original, TrackCatalogDraft draft)
    {
        if (ReferenceEquals(original, draft)) return true;
        if (original.Title != draft.Title || original.ParentId != draft.ParentId || original.AutoGroup != draft.AutoGroup ||
            !original.Artists.AsSpan().SequenceEqual(draft.Artists) || original.Versions.Length != draft.Versions.Length)
            return false;
        for (int i = 0; i < draft.Versions.Length; i++)
        {
            var before = original.Versions[i];
            var after = draft.Versions[i];
            if (before.Kind != after.Kind || before.Detail != after.Detail || !before.Artists.AsSpan().SequenceEqual(after.Artists))
                return false;
        }
        return true;
    }
}
