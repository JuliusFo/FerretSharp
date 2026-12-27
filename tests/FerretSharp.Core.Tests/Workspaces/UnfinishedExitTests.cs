using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.Workspaces;

/// <summary>Review 3.83.0 windows, A3: what was open when Windows ended the session by force.</summary>
public sealed class UnfinishedExitTests : IDisposable
{
    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string FilePath => _folder.Combine("unfinished-exit.json");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_next_start_hears_of_it_once_unless_the_app_ended_in_order(bool byForce)
    {
        var work = new UnfinishedWork(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero), ["Kasse › Workspace 1: 3 geschrieben"]);
        var session = new UnfinishedExit(FilePath);
        Assert.True(await session.NoteAsync(work, Ct));
        if (!byForce)
        {
            session.Forget();
        }

        new UnfinishedExit(FilePath).Forget(); // a start that failed: nobody has read it (deep review 3.84.0 app-host, AH8)

        var taken = await new UnfinishedExit(FilePath).TakeAsync(Ct);

        Assert.Equal(byForce ? work.Lines : null, taken?.Lines);
        Assert.Null(await new UnfinishedExit(FilePath).TakeAsync(Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{ "version": 1, "lines": [null] }""")]
    [InlineData("""{ "version": 9, "lines": ["x"] }""")]
    public async Task A_file_that_says_nothing_says_nothing(string content)
    {
        await File.WriteAllTextAsync(FilePath, content, Ct);

        Assert.Null(await new UnfinishedExit(FilePath).TakeAsync(Ct));
    }

    public void Dispose() => _folder.Dispose();
}
