using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Common;

/// <summary>
/// An unnamed <c>@container</c> query answers to the nearest container of the element, whichever that is: a container
/// added later between them changes the layout silently. Every query names its container, and that name is declared
/// (decision of the user, 2026-12-04, after the review of fix report-layout).
/// </summary>
public sealed partial class ContainerQueryStyleTests
{
    [Fact]
    public void Every_container_query_names_a_declared_container()
    {
        var css = CssRules.Text();
        var declared = Declared().Matches(css).Select(m => m.Groups[1].Value).ToHashSet();

        var queries = Query().Matches(css).Select(m => m.Groups[1].Value).ToList();

        Assert.NotEmpty(queries);
        Assert.All(queries, name => Assert.Contains(name, declared));
    }

    /// <summary>The name of a container query; empty if it has none (the condition follows directly).</summary>
    [GeneratedRegex(@"@container\s+([\w-]*)\s*\(")]
    private static partial Regex Query();

    /// <summary>A declared container name: the shorthand <c>container: name / …</c> or <c>container-name: name</c>.</summary>
    [GeneratedRegex(@"\bcontainer(?:-name)?\s*:\s*([\w-]+)")]
    private static partial Regex Declared();
}
