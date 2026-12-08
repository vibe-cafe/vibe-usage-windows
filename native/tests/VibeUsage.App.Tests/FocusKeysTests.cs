using System.Collections.Generic;
using VibeUsage.App.Panel;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>A card drawn again alone forgets the keyboard keys of its old buttons, not ones drawn since.</summary>
public class FocusKeysTests
{
    private sealed class Control(string name)
    {
        public override string ToString() => name;
    }

    [Fact]
    public void ACardForgetsTheButtonsItNoLongerHas()
    {
        var tab = new Control("tab");
        var oldRetry = new Control("old retry");
        var oldFold = new Control("old fold");
        var keys = new Dictionary<string, Control> { ["classic-tab-Cursor"] = tab };

        // Drawing the card registers its buttons.
        var before = new Dictionary<string, Control>(keys);
        keys["retry-Cursor"] = oldRetry;
        keys["quota-fold-Cursor"] = oldFold;
        var owned = FocusKeys.Added(before, keys);
        Assert.Equal(new[] { "retry-Cursor", "quota-fold-Cursor" }, System.Array.ConvertAll(owned, p => p.Key));

        // Drawn again alone: its old keys go, then the new card registers what it has (a fold, no retry).
        var newFold = new Control("new fold");
        FocusKeys.Forget(keys, owned);
        keys["quota-fold-Cursor"] = newFold;
        Assert.False(keys.ContainsKey("retry-Cursor"));
        Assert.Same(newFold, keys["quota-fold-Cursor"]);
        Assert.Same(tab, keys["classic-tab-Cursor"]);

        // A key another part took over meanwhile stays.
        var other = new Control("other");
        keys["retry-Cursor"] = other;
        FocusKeys.Forget(keys, owned);
        Assert.Same(other, keys["retry-Cursor"]);
    }
}
