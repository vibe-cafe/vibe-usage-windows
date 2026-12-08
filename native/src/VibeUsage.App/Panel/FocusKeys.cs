using System.Collections.Generic;
using System.Linq;

namespace VibeUsage.App.Panel;

/// <summary>
/// The panel's keyboard keys (name → control, for putting the keyboard back after a redraw)
/// that one drawn part owns: a part drawn again alone forgets its old controls, so a button it
/// no longer has (a 「重试」 gone with the error) is not found again after it left the panel.
/// </summary>
internal static class FocusKeys
{
    /// <summary>The keys a part's drawing registered: new, or pointing at another control than before.</summary>
    public static KeyValuePair<string, T>[] Added<T>(IReadOnlyDictionary<string, T> before, IReadOnlyDictionary<string, T> after) where T : class =>
        after.Where(p => !before.TryGetValue(p.Key, out var was) || !ReferenceEquals(was, p.Value)).ToArray();

    /// <summary>Drops the keys still pointing at a part's old controls; one taken over meanwhile stays.</summary>
    public static void Forget<T>(IDictionary<string, T> keys, IEnumerable<KeyValuePair<string, T>> owned) where T : class
    {
        foreach (var (key, control) in owned)
            if (keys.TryGetValue(key, out var now) && ReferenceEquals(now, control)) keys.Remove(key);
    }
}
