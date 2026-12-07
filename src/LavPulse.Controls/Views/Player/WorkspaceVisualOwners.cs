using System;
using System.Runtime.CompilerServices;

namespace Laveyana.LavPulse.Controls;

/// <summary>Owner lookup for controls hosted outside the player's own visual subtree.
/// All registrations and queries run on their owning UI dispatcher.</summary>
internal sealed class WorkspaceVisualOwners<TElement, TOwner>
    where TElement : class where TOwner : class
{
    private readonly ConditionalWeakTable<TElement, WeakReference<TOwner>> _owners = new();

    internal void Register(TElement root, TOwner owner)
    {
        if (_owners.TryGetValue(root, out var existing) &&
            existing.TryGetTarget(out var current))
        {
            if (ReferenceEquals(current, owner)) return;
            throw new InvalidOperationException("The visual root already has a workspace owner.");
        }
        _owners.Remove(root);
        _owners.Add(root, new(owner));
    }

    internal void Unregister(TElement root, TOwner owner)
    {
        if (_owners.TryGetValue(root, out var existing) &&
            existing.TryGetTarget(out var current) && ReferenceEquals(current, owner))
            _owners.Remove(root);
    }

    internal TOwner? Find(TElement element, Func<TElement, TElement?> parent,
        Func<TElement, TOwner?> directOwner, Func<TElement, TOwner, bool> isCurrent)
    {
        for (TElement? current = element; current is not null; current = parent(current))
        {
            if (directOwner(current) is { } direct) return direct;
            if (!_owners.TryGetValue(current, out var reference)) continue;
            // Do not cross a stale registered workspace boundary to find
            // an unrelated outer owner.
            return reference.TryGetTarget(out var owner) && isCurrent(current, owner) ? owner : null;
        }
        return null;
    }
}
