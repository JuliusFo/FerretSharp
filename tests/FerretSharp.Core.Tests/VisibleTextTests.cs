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
}
