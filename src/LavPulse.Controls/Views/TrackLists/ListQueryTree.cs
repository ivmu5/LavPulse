#if LAVPULSE_NEXT_SHARED_UI
namespace Laveyana.LavPulse.Controls;

internal static class ListQueryTree
{
    internal static IReadOnlyList<int> Project(int[] parents, IEnumerable<int> sortedMatches, Func<int, bool> expanded)
    {
        var ranking = new int[parents.Length];
        Array.Fill(ranking, int.MaxValue);
        int rank = 0;
        foreach (int match in sortedMatches)
        {
            for (int index = match; index >= 0 && ranking[index] > rank; index = parents[index]) ranking[index] = rank;
            rank++;
        }

        var children = new Dictionary<int, List<int>>();
        for (int i = 0; i < parents.Length; i++)
        {
            if (ranking[i] == int.MaxValue) continue;
            if (!children.TryGetValue(parents[i], out var siblings)) children.Add(parents[i], siblings = []);
            siblings.Add(i);
        }
        foreach (var siblings in children.Values)
        {
            siblings.Sort((left, right) =>
            {
                int order = ranking[left].CompareTo(ranking[right]);
                return order == 0 ? left.CompareTo(right) : order;
            });
        }
        var result = new List<int>();
        var pending = new Stack<int>();
        Push(-1);
        while (pending.TryPop(out int index))
        {
            result.Add(index);
            if (expanded(index)) Push(index);
        }
        return result;

        void Push(int parent)
        {
            if (!children.TryGetValue(parent, out var siblings)) return;
            for (int i = siblings.Count - 1; i >= 0; i--) pending.Push(siblings[i]);
        }
    }
}
#endif
