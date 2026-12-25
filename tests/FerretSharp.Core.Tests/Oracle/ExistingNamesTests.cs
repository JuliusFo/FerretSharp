using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Oracle;

public sealed class ExistingNamesTests
{
    /// <summary>
    /// Code review of R21, 4: a model file with a schema per entity made one round trip for each. Every name and its schema are
    /// still asked for in the same statement.
    /// </summary>
    [Fact]
    public void Names_in_many_schemas_are_looked_up_together()
    {
        var names = Enumerable.Range(0, 10_000).Select(i => new TableRef($"S{i}", $"T{i % 9000}")).ToHashSet();

        var statements = OracleSchemaReader.ExistingStatements(names).Select(s => (s.Sql, Values: s.Binds.Select(b => (string)b.Value!).ToHashSet())).ToList();

        Assert.Equal(20, statements.Count);
        Assert.All(names, n => Assert.Contains(statements, s => s.Values.Contains(n.Owner) && s.Values.Contains(n.Name)));
    }
}
