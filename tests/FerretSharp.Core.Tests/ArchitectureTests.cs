using FerretSharp.Core;

namespace FerretSharp.Core.Tests;

public class ArchitectureTests
{
    private static readonly string[] ForbiddenAssemblies =
    [
        "PresentationCore",
        "PresentationFramework",
        "WindowsBase",
        "System.Windows.Forms",
    ];

    [Fact]
    public void Core_does_not_reference_ui_assemblies()
    {
        var referenced = typeof(AppPaths).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToList();

        Assert.DoesNotContain(referenced, name => ForbiddenAssemblies.Contains(name));
    }

    /// <summary>
    /// Review 3.83.0, B3 (and 3.76.0, B19): a member moved or added between a comment and its member leaves two in a row, the first
    /// saying something wrong about the second.
    /// </summary>
    [Fact]
    public void No_member_has_the_summary_of_another_one_before_its_own()
    {
        var root = FerretSharp.Testing.Repository.Root;
        var found = new[] { "src", "tests" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => (File: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f.File), @"</summary>\s*///\s*<summary>"))
            .Select(f => f.Relative)
            .ToList();

        FerretSharp.Testing.Findings.AssertNone(found);
    }

    /// <summary>Dates of the database as they stand there, without a time zone – and TimeText itself.</summary>
    private static readonly string[] OwnTimeFormats =
    [
        "src/FerretSharp.UI/State/Shell/TimeText.cs", "src/FerretSharp.UI/Components/Grid/ColumnInspector.razor",
        "src/FerretSharp.UI/Components/PlSql/PlSqlHeader.razor", "src/FerretSharp.UI/Components/Schema/ObjectHeader.razor",
    ];

    /// <summary>
    /// Reviews 3.75.0 (A26), 3.83.0 (A33) and of R15: times of the app go through <c>TimeText</c> – the user's culture and time
    /// zone; three reviews found further places with a format of their own.
    /// </summary>
    [Fact]
    public void Times_in_the_ui_are_written_by_TimeText()
    {
        var root = FerretSharp.Testing.Repository.Root;
        var format = new System.Text.RegularExpressions.Regex("\\? \"[gGtT]\" :|ToString\\(\"(?:[gGtTdDfF]|[^\"]*(?:HH|hh|yyyy)[^\"]*)\"");
        var found = Directory.EnumerateFiles(Path.Combine(root, "src", "FerretSharp.UI"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => (File: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal)
                        && !OwnTimeFormats.Contains(f.Relative))
            .SelectMany(f => File.ReadLines(f.File).Where(line => format.IsMatch(line)).Select(line => f.Relative + ": " + line.Trim()))
            .ToList();

        FerretSharp.Testing.Findings.AssertNone(found);
    }

    /// <summary>Where SQL and DDL text may be written (CLAUDE.md §4): the query builders, the Oracle layer, the DDL texts.</summary>
    private static readonly string[] SqlFolders = ["src/FerretSharp.Core/Query/", "src/FerretSharp.Core/Oracle/", "src/FerretSharp.Core/Ddl/"];

    /// <summary>Statement text outside them that only shows an example (allowed: "display of a generated statement").</summary>
    private static readonly (string File, string Text)[] SqlShownOnly =
    [
        ("src/FerretSharp.UI/Components/Sql/SqlView.razor", "Placeholder="),
        ("src/FerretSharp.UI/State/Settings/SettingsCatalog.cs", "LockWaitClause = "),
    ];

    /// <summary>
    /// A string that starts a statement, as written by hand: keywords upper case, as everywhere in FerretSharp. Also a raw string whose text
    /// begins in the next line (review 3.86.0, C5).
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex StatementText = new(
        "(?:\"\"\"[ \\t]*\\r?\\n[ \\t]*|\"[ ]*)(?:SELECT |INSERT INTO |UPDATE [A-Za-z\"]|DELETE FROM |MERGE INTO |GRANT [A-Z]+[ ,]|REVOKE [A-Z]+[ ,]|ALTER (?:TABLE|USER|SESSION|INDEX|TRIGGER|SEQUENCE) "
        + "|CREATE (?:OR REPLACE )?(?:TABLE|INDEX|VIEW|TRIGGER|SEQUENCE) |DROP (?:TABLE|INDEX|VIEW|TRIGGER) |COMMENT ON )");

    /// <summary>The lines of <paramref name="text"/> in which a statement's text starts, without comments.</summary>
    private static IEnumerable<string> StatementLines(string text) => StatementText.Matches(text)
        .Select(m => (Start: text.LastIndexOf('\n', m.Index) + 1, End: text.IndexOf('\n', m.Index + m.Length) is >= 0 and var end ? end : text.Length))
        .Select(l => string.Join(' ', text[l.Start..l.End].Split('\n', StringSplitOptions.TrimEntries)))
        .Where(line => !line.StartsWith("//", StringComparison.Ordinal) && !line.StartsWith('*') && !line.StartsWith("@*", StringComparison.Ordinal))
        .Distinct();

    [Theory]
    [InlineData("    var sql = \"SELECT 1 FROM dual\";", true)]
    [InlineData("    var sql = $\"\"\"\n        SELECT {x}\n        \"\"\";", true)]
    [InlineData("    var sql = \"\"\"\r\n\tMERGE INTO t\r\n\t\"\"\";", true)]
    [InlineData("    var sql = \"GRANT SELECT ON t TO u\";", true)]
    [InlineData("    // as \"SELECT 1\"", false)]
    [InlineData("    var text = \"\"\"\n        Selected rows\n        \"\"\";", false)]
    public void The_tripwire_for_sql_sees_every_kind_of_string(string code, bool found) => Assert.Equal(found, StatementLines(code).Any());

    /// <summary>
    /// Review 3.44.0, C11: only the reference to WPF had a tripwire. SQL in a component or a state class would pass the
    /// guards (it is a query), but bypass the builders: binds, quoting, the deterministic order.
    /// </summary>
    [Fact]
    public void Sql_text_is_written_only_in_query_oracle_and_ddl()
    {
        var root = FerretSharp.Testing.Repository.Root;
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => (File: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal)
                        && !SqlFolders.Any(folder => f.Relative.StartsWith(folder, StringComparison.Ordinal)))
            .SelectMany(f => StatementLines(File.ReadAllText(f.File)).Select(line => f.Relative + ": " + line))
            .Where(hit => !SqlShownOnly.Any(allowed => hit.StartsWith(allowed.File + ": ", StringComparison.Ordinal) && hit.Contains(allowed.Text, StringComparison.Ordinal)))
            .ToList();

        FerretSharp.Testing.Findings.AssertNone(found);
    }

    /// <summary>The files that name the built-in environments: labels and short labels, nothing that protects.</summary>
    private static readonly string[] KindLabels =
        ["src/FerretSharp.Core/Connections/ConnectionKind.cs", "src/FerretSharp.Core/Connections/ConnectionEnvironment.cs", "src/FerretSharp.UI/State/Connections/ConnectionKindInfo.cs",
            // DBeaver's own connection types ("prod" there is DBeaver's name), mapped to an environment on import.
            "src/FerretSharp.Core/Connections/Transfer/DbeaverConnections.cs"];

    private static readonly System.Text.RegularExpressions.Regex ProdComparison = new(
        @"[!=]=\s*ConnectionKind\.Prod\b|ConnectionKind\.Prod\s*[!=]=|Equals\(\s*ConnectionKind\.Prod\b|ConnectionKind\.Prod\.Equals\("
        + @"|is\s+(not\s+)?ConnectionKind\.Prod\b|Kind:\s*(not\s+)?ConnectionKind\.Prod\b"
        + @"|[!=]=\s*""prod""|""prod""\s*[!=]=|Equals\([^)]*""prod""" // the id itself (review WP-103)
        + @"|is\s+(not\s+)?""prod""|Id:\s*(not\s+)?""prod""|""prod""\s*=>|case\s+""prod""\s*:", // as a pattern (review 3.75.0, C9)
        System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>
    /// WP-103: production is the flag of the user's environment – every check asks <c>ConnectionProfile.IsProduction</c>
    /// (or the list), never compares the id with <c>ConnectionKind.Prod</c>: an own production environment would get through.
    /// </summary>
    [Fact]
    public void Production_is_asked_by_its_flag_never_by_comparing_with_Prod()
    {
        var root = FerretSharp.Testing.Repository.Root;
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => (File: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal)
                        && !KindLabels.Contains(f.Relative))
            .SelectMany(f => File.ReadLines(f.File).Where(line => ProdComparison.IsMatch(line)).Select(line => f.Relative + ": " + line.Trim()))
            .ToList();

        FerretSharp.Testing.Findings.AssertNone(found);
    }

    /// <summary>
    /// What a table's grid and footer read, they read where the tab reads (<c>TabData</c>): time travel and a watched tab have a
    /// session of their own (deep review 3.83.0 read path, A14).
    /// </summary>
    [Fact]
    public void A_table_tab_reads_only_where_TabData_says()
    {
        var grid = Path.Combine(FerretSharp.Testing.Repository.Root, "src", "FerretSharp.UI", "Components", "Grid");
        FerretSharp.Testing.Findings.AssertNone(
            [.. new[] { "FerretGrid.razor", "TabFooter.razor" }.Where(f => File.ReadAllText(Path.Combine(grid, f)).Contains(".GetDataAsync(", StringComparison.Ordinal))]);
    }
}
