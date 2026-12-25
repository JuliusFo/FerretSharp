namespace FerretSharp.Core.Tests;

public sealed class VisibleTextTests
{
    /// <summary>Review 3.83.0 windows, A31: a mark that turns the writing direction, a line break (its own line in the log), blanks around.</summary>
    [Theory]
    [InlineData("DEV\u202EDORP", "DEVDORP")]
    [InlineData("A\r\nB", "AB")]
    [InlineData("A\u2028B\u2029C", "ABC")]
    [InlineData(" Kasse › Prüfung 🦡 ", "Kasse › Prüfung 🦡")]
    [InlineData("\u200B", "")]
    [InlineData(null, "")]
    public void Names_lose_what_nobody_sees(string? text, string expected)
    {
        Assert.Equal(expected, VisibleText.Clean(text));
        Assert.True(VisibleText.IsClean(VisibleText.Clean(text)));
    }

    /// <summary>
    /// Code review R23, 3: fillers that are letters or symbols to Unicode passed for visible, so a second "Production" stood beside
    /// the real one. Only names of connections and groups keep the selector of an emoji, and only where it draws one.
    /// </summary>
    [Theory]
    [InlineData("Production\u3164", "Production", "Production")]
    [InlineData("Pro\u2800duction\u115F\u1160\uFFA0\u034F", "Production", "Production")]
    [InlineData("Production\uFE0F", "Production", "Production")]
    [InlineData("Production\U000E0100", "Production", "Production")] // the selectors beyond the first plane
    [InlineData("❤\uFE0F ERP", "❤ ERP", "❤\uFE0F ERP")]
    [InlineData("❤\uFE0F\uFE0F ERP", "❤ ERP", "❤\uFE0F ERP")]
    [InlineData("1\uFE0F\u20E3 ERP 1\uFE0F", "1\u20E3 ERP 1", "1\uFE0F\u20E3 ERP 1")]
    [InlineData("\uFE0F", "", "")]
    public void A_filler_is_hidden_and_an_emoji_keeps_its_selector_only_where_asked(string text, string name, string withEmoji)
    {
        Assert.False(VisibleText.IsClean(text));
        Assert.Equal((name, withEmoji), (VisibleText.Clean(text), VisibleText.Clean(text, emoji: true)));
        Assert.True(VisibleText.IsClean(withEmoji, emoji: true));
        Assert.Equal(text == withEmoji, VisibleText.IsClean(text, emoji: true));
    }
}
