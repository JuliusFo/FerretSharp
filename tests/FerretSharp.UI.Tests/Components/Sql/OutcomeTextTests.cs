using Bunit;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>What stands under a statement that wrote, and under a block's output (deep review 3.83.0 SQL run, C12: F2, F3).</summary>
public sealed class OutcomeTextTests : ComponentTest
{
    [Fact]
    public void A_write_says_whether_it_is_open_taken_back_or_ended()
    {
        var texts = new[] { WriteFate.Open, WriteFate.Undone, WriteFate.Ended }
            .Select(fate => Render<WriteOutcome>(p => p.Add(c => c.Rows, 3).Add(c => c.Fate, fate)).Find("p").TextContent).ToList();

        Assert.All(texts, t => Assert.Contains("3", t, StringComparison.Ordinal));
        Assert.Equal(3, texts.Distinct().Count());
        Assert.Contains("zurückgenommen", texts[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Output_that_was_cut_says_so(bool cut)
    {
        var output = Render<PlSqlOutput>(p => p.AddCascadingValue(App.Shell).Add(c => c.Lines, ["a", null, "b"]).Add(c => c.Cut, cut));

        Assert.Equal("a\n\nb", output.Find("pre").TextContent);
        Assert.Equal(cut, output.FindAll(".hint").Count == 1);
    }
}
