using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>When an open view of the dictionary reads again (deep review 3.86.0 schema-objects, A5).</summary>
public sealed class SchemaFollowerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_a_schema_read_again_is_a_reason()
    {
        SchemaCache Schema() => new(FakeDatabase.Reader(TestApp.Kunden), "APP_USER");
        var (follower, schema) = (new SchemaFollower(), Schema());
        await schema.LoadAsync(Ct);
        Assert.False(follower.Moved(schema)); // the view reads for the first time anyway
        Assert.False(follower.Moved(schema));
        await schema.RefreshAsync(Ct);
        Assert.True(follower.Moved(schema));
        Assert.False(follower.Moved(schema));

        // Shown from the cache and checked since: the view itself asked the database all along. Another connect builds the views anew.
        var cached = Schema();
        cached.Fill(schema.State!);
        Assert.False(follower.Moved(cached));
        await cached.LoadAsync(Ct);
        Assert.False(follower.Moved(cached));
        await cached.RefreshAsync(Ct);
        Assert.True(follower.Moved(cached));

        // Hidden from before the check until after DDL (code review of R38, M2).
        var hidden = Schema();
        hidden.Fill(schema.State!);
        follower.Moved(hidden);
        await hidden.LoadAsync(Ct);
        await hidden.RefreshAsync(Ct);
        Assert.True(follower.Moved(hidden));
    }
}
