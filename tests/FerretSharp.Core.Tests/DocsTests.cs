using System.Text.RegularExpressions;

namespace FerretSharp.Core.Tests;

/// <summary>
/// Keeps the docs in the shape they were tidied into (2026-12-22): the package index grew from 17 to 114 KB in two months
/// because nothing checked its rows. One short row per package, every package file listed where it belongs, no link into
/// nothing. Pure docs commits go straight to <c>main</c>, so run it before pushing them (<c>CLAUDE.md</c> §6).
/// </summary>
public sealed partial class DocsTests
{
    private const string Packages = "docs/work-packages/";
    private const int MaxRow = 300;

    [Fact]
    public void The_package_index_has_short_rows_and_lists_every_built_package() =>
        Findings.AssertNone(PackageProblems(Repository.Root));

    [Fact]
    public void Relative_links_in_the_docs_lead_somewhere() =>
        Findings.AssertNone(LinkProblems(Repository.Root));

    /// <summary>Review 3.86.0, D3: four reviews in a row found actions missing in the table of shortcuts.</summary>
    [Fact]
    public void Every_shortcut_action_stands_in_the_table_of_the_architecture()
    {
        var text = File.ReadAllText(Path.Combine(Repository.Root, "docs", "architecture.md"));
        var table = text[text.IndexOf("## 3. Shortcuts", StringComparison.Ordinal)..];
        var rows = table.Split('\n').Where(l => l.StartsWith('|')).ToList();
        string[] workspaces = [.. Enumerable.Range(2, 7).Select(i => $"SwitchWorkspace{i}")]; // the row names the first and the last

        Findings.AssertNone([.. Enum.GetNames<Core.Settings.ShortcutAction>().Except(workspaces)
            .Where(a => !rows.Any(r => r.Contains($"`{a}`", StringComparison.Ordinal))).Select(a => $"docs/architecture.md, section 3: no row names {a}")]);
    }

    [Fact]
    public void The_package_check_finds_every_kind_of_problem()
    {
        using var folder = new TestFolder();
        Write(folder, Packages + "README.md",
            "| Version | " + new string('x', MaxRow) + " |", // the versions above the overview may be longer
            "## Übersicht",
            "| [WP-01](wp-01-built.md) | Short | Core | 1.0.0 | – |",
            "| [WP-02](wp-02-long.md) | " + new string('x', MaxRow) + " | Core | 1.0.0 | – |",
            "| [WP-03](wp-03-planned-in-index.md) | Short | Core | – | – |",
            "| [WP-07](wp-07-released.md) | Short | Core | 1.1.0 | – |",
            "## Neues Protokoll");
        Write(folder, "docs/roadmap.md",
            "| [WP-03](work-packages/wp-03-planned-in-index.md) | Topic | open |",
            "| [WP-04](work-packages/wp-04-planned.md) | Topic | open |",
            "| [WP-06](work-packages/wp-06-built-only-in-roadmap.md) | Topic | open |",
            "| [WP-01, part 2](work-packages/wp-01-built.md#part-2-geplant) | Topic | open |"); // a section may stay
        Write(folder, Packages + "wp-01-built.md", "# WP-01 → Release 1.0.0", "## Part 2 (geplant)");
        Write(folder, Packages + "wp-02-long.md", "# WP-02 → Release 1.0.0");
        Write(folder, Packages + "wp-03-planned-in-index.md", "# WP-03 (geplant)");
        Write(folder, Packages + "wp-04-planned.md", "# WP-04 (geplant)");
        Write(folder, Packages + "wp-05-planned-nowhere.md", "# WP-05 (geplant)");
        Write(folder, Packages + "wp-06-built-only-in-roadmap.md", "# WP-06");
        Write(folder, Packages + "wp-07-released.md", "# WP-07", "Release 1.1.0");

        Assert.Collection(
            PackageProblems(folder.Path),
            p => Assert.StartsWith("docs/work-packages/README.md:4: the row has ", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-07-released.md: released with 1.1.0", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-03-planned-in-index.md: planned, but in the index", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-05-planned-nowhere.md: planned, but not in docs/roadmap.md", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-06-built-only-in-roadmap.md: built, but not in the index", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-06-built-only-in-roadmap.md: built, but still in docs/roadmap.md", p, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("## Pakete", "| [WP-01](wp-01-built.md) | Short | Core | 1.0.0 | – |")]
    [InlineData("## Übersicht", "Text only")]
    public void The_package_check_does_not_pass_without_its_table(string heading, string row)
    {
        using var folder = new TestFolder();
        Write(folder, Packages + "README.md", heading, row);
        Write(folder, "docs/roadmap.md", "# Roadmap");

        Assert.Equal(["docs/work-packages/README.md: no package rows below \"## Übersicht\"."], PackageProblems(folder.Path));
    }

    [Fact]
    public void The_link_check_finds_missing_files_and_headings()
    {
        using var folder = new TestFolder();
        Write(folder, "CLAUDE.md", "[docs](docs/a.md)");
        Write(folder, "README.md",
            "[gone](docs/gone.md) [case](docs/A.md) [folder case](Docs/a.md)",
            "<a href=\"#getting-started\">start</a> <a href=\"docs/a.md\">a</a> <a href=\"https://example.com/x.md\">web</a>",
            "<source srcset=\"docs/dark.png\"><img alt=\"x\" src=\"docs/light.png\">",
            "## Getting started");
        Write(folder, "docs/a.md",
            "# Größe & `Code` – neu",
            "## Twice",
            "## Twice",
            "[self](#größe--code--neu) [second](#twice-1) [up](../README.md) [folder](sub/) [root](/docs/a.md) [web](https://example.com/x.md)",
            "`[code](nowhere.md)`",
            "```",
            "[fenced](nowhere.md)",
            "```",
            "[no heading](#twice-2)");
        Write(folder, "docs/sub/b.md", "![image](missing.png) [other](../a.md#gone)",
            "[share](//host/share/a.md) [escaped](%5C%5Chost%5Cshare%5Ca.md) [drive](C%3A/a.md) [up](../../../a.md)");

        Assert.Equal(
            [
                "README.md:1: Docs/a.md does not exist (upper and lower case count).",
                "README.md:1: docs/A.md does not exist (upper and lower case count).",
                "README.md:1: docs/gone.md does not exist (upper and lower case count).",
                "README.md:3: docs/dark.png does not exist (upper and lower case count).",
                "README.md:3: docs/light.png does not exist (upper and lower case count).",
                "docs/a.md:9: #twice-2 has no heading.",
                "docs/sub/b.md:1: ../a.md#gone has no heading.",
                "docs/sub/b.md:1: missing.png does not exist (upper and lower case count).",
                "docs/sub/b.md:2: %5C%5Chost%5Cshare%5Ca.md leads out of the repository.",
                "docs/sub/b.md:2: ../../../a.md leads out of the repository.",
                "docs/sub/b.md:2: //host/share/a.md leads out of the repository.",
                "docs/sub/b.md:2: C%3A/a.md leads out of the repository.",
            ],
            LinkProblems(folder.Path).Order(StringComparer.Ordinal));
    }

    private static List<string> PackageProblems(string root)
    {
        var problems = new List<string>();
        var index = File.ReadAllLines(Path.Combine(root, Packages, "README.md"));
        var overview = false;
        var rows = 0;
        for (var i = 0; i < index.Length; i++)
        {
            if (index[i].StartsWith("## ", StringComparison.Ordinal))
            {
                overview = index[i].StartsWith("## Übersicht", StringComparison.Ordinal);
            }
            else if (overview && index[i].StartsWith('|'))
            {
                rows += Link().Count(index[i]) > 0 ? 1 : 0;
                if (index[i].Length > MaxRow)
                {
                    problems.Add($"{Packages}README.md:{i + 1}: the row has {index[i].Length} characters, at most {MaxRow} – one short line, details and class names belong in the protocol.");
                }
            }
        }

        if (rows == 0)
        {
            problems.Add($"{Packages}README.md: no package rows below \"## Übersicht\".");
        }

        problems.AddRange(ReleaseProblems(root, index));
        var built = Targets(index, "");
        var planned = Targets(File.ReadAllLines(Path.Combine(root, "docs/roadmap.md")), "work-packages/");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, Packages), "*.md").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            if (name == "README.md")
            {
                continue;
            }

            if (!File.ReadLines(file).First().Contains("(geplant)", StringComparison.Ordinal))
            {
                if (!built.Contains(name))
                {
                    problems.Add($"{Packages}{name}: built, but not in the index ({Packages}README.md); a planned package has \"(geplant)\" in its heading.");
                }

                if (planned.Contains(name))
                {
                    problems.Add($"{Packages}{name}: built, but still in docs/roadmap.md – take its line out (a link to one of its sections may stay).");
                }

                continue;
            }

            if (built.Contains(name))
            {
                problems.Add($"{Packages}{name}: planned, but in the index – once built, take \"(geplant)\" out of the heading.");
            }

            if (!planned.Contains(name))
            {
                problems.Add($"{Packages}{name}: planned, but not in docs/roadmap.md.");
            }
        }

        return problems;
    }

    /// <summary>
    /// A released package has its version in the heading of its protocol too (docs/release.md): forgotten in three reviews in a row
    /// (3.70.0 D1, 3.75.0 D2, 3.83.0 D3).
    /// </summary>
    private static IEnumerable<string> ReleaseProblems(string root, string[] index)
    {
        foreach (var row in index.SkipWhile(line => !line.StartsWith("## Übersicht", StringComparison.Ordinal)).Where(line => line.StartsWith('|')))
        {
            var cells = row.Trim('|', ' ').Split(" | ");
            var versions = cells.Length < 2 ? [] : Version().Matches(cells[^2]).Select(m => m.Value).ToList();
            if (versions.Count == 0 || Link().Match(row) is not { Success: true } link || link.Groups["anchor"].Success
                || Path.Combine(root, Packages, link.Groups["path"].Value) is var file && !File.Exists(file))
            {
                continue;
            }

            if (!versions.Any(File.ReadLines(file).First().Contains))
            {
                yield return $"{Packages}{link.Groups["path"].Value}: released with {versions[0]}, its heading does not say so (\"… → Release {versions[0]}\").";
            }
        }
    }

    [GeneratedRegex(@"\b\d+\.\d+\.\d+\b")]
    private static partial Regex Version();

    /// <summary>The files directly below <paramref name="prefix"/> that the lines link to as a whole, not one of their sections.</summary>
    private static HashSet<string> Targets(string[] lines, string prefix) =>
        [.. lines.SelectMany(line => Link().Matches(line)).Where(m => !m.Groups["anchor"].Success).Select(m => m.Groups["path"].Value)
            .Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Select(path => path[prefix.Length..])];

    private static List<string> LinkProblems(string root)
    {
        var problems = new List<string>();
        var files = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Concat([Path.Combine(root, "README.md"), Path.Combine(root, "CLAUDE.md")]);
        foreach (var file in files)
        {
            var name = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (var (line, number) in Prose(file))
            {
                foreach (var link in Link().Matches(InlineCode().Replace(line, "")).Where(m => !m.Groups["path"].Value.Contains(':', StringComparison.Ordinal)))
                {
                    var (path, anchor) = (link.Groups["path"].Value, link.Groups["anchor"].Value);
                    var target = path.Length == 0 ? name : Resolve(name, Uri.UnescapeDataString(path));
                    if (target is null)
                    {
                        problems.Add($"{name}:{number}: {path} leads out of the repository.");
                    }
                    else if (!Exists(root, target))
                    {
                        problems.Add($"{name}:{number}: {path} does not exist (upper and lower case count).");
                    }
                    else if (anchor.Length > 0 && target.EndsWith(".md", StringComparison.Ordinal) && !Anchors(Path.Combine(root, target)).Contains(Uri.UnescapeDataString(anchor)))
                    {
                        problems.Add($"{name}:{number}: {path}#{anchor} has no heading.");
                    }
                }
            }
        }

        return problems;
    }

    /// <summary>
    /// The link's target relative to the repository, or null if it leads out of it. Text only, before any file access: a
    /// target such as <c>//host/share</c> would sign in on another machine (reviews 3.31.0 A4, 3.44.0 A31), and the docs of a
    /// pull request come from outside. A leading '/' is the repository, as on GitHub.
    /// </summary>
    private static string? Resolve(string from, string path)
    {
        if (path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        List<string> parts = path.StartsWith('/') ? [] : [.. from.Split('/')[..^1]];
        foreach (var part in path.Split('/').Where(p => p is not ("" or ".")))
        {
            if (part != "..")
            {
                parts.Add(part);
            }
            else if (parts.Count == 0)
            {
                return null;
            }
            else
            {
                parts.RemoveAt(parts.Count - 1);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>Compares the names as written: Windows would find a file in the wrong case, GitHub and the Linux CI do not.</summary>
    private static bool Exists(string root, string path)
    {
        var current = root;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Directory.Exists(current) || !Directory.EnumerateFileSystemEntries(current).Any(e => Path.GetFileName(e) == part))
            {
                return false;
            }

            current = Path.Combine(current, part);
        }

        return true;
    }

    /// <summary>The lines outside fenced code blocks, with their numbers.</summary>
    private static IEnumerable<(string Line, int Number)> Prose(string file)
    {
        var fenced = false;
        var number = 0;
        foreach (var line in File.ReadLines(file))
        {
            number++;
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }
            else if (!fenced)
            {
                yield return (line, number);
            }
        }
    }

    /// <summary>The anchors GitHub gives the headings: lower case, only letters, digits, '-' and '_', repeated ones numbered.</summary>
    private static HashSet<string> Anchors(string file)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var heading in Prose(file).Select(l => Heading().Match(l.Line)).Where(m => m.Success))
        {
#pragma warning disable CA1308 // GitHub's anchors are lower case
            var anchor = NotInAnchor().Replace(heading.Groups["text"].Value.Trim().ToLowerInvariant(), "").Replace(' ', '-');
#pragma warning restore CA1308
            var name = anchor;
            for (var i = 1; !anchors.Add(name); i++)
            {
                name = $"{anchor}-{i}";
            }
        }

        return anchors;
    }

    private static void Write(TestFolder folder, string path, params string[] lines)
    {
        var file = folder.Combine(path.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, lines);
    }

    /// <summary>A Markdown link or image, or an HTML attribute (the screenshots of the README are <c>picture</c> elements).</summary>
    [GeneratedRegex("""\]\((?<path>[^)\s#]*)(#(?<anchor>[^)\s]+))?\)|\b(src|srcset|href)="(?<path>[^"\s#]*)(#(?<anchor>[^"\s]+))?""")]
    private static partial Regex Link();

    [GeneratedRegex("`[^`]*`")]
    private static partial Regex InlineCode();

    [GeneratedRegex("^#{1,6} (?<text>.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex NotInAnchor();
}
