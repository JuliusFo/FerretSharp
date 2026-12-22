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
        Assert.Empty(PackageProblems(Repository.Root));

    [Fact]
    public void Relative_links_in_the_docs_lead_somewhere() =>
        Assert.Empty(LinkProblems(Repository.Root));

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
            "## Neues Protokoll");
        Write(folder, "docs/roadmap.md",
            "| [WP-03](work-packages/wp-03-planned-in-index.md) | Topic | open |",
            "| [WP-04](work-packages/wp-04-planned.md) | Topic | open |",
            "| [WP-06](work-packages/wp-06-built-only-in-roadmap.md) | Topic | open |");
        Write(folder, Packages + "wp-01-built.md", "# WP-01 → Release 1.0.0", "## Part 2 (geplant)");
        Write(folder, Packages + "wp-02-long.md", "# WP-02 → Release 1.0.0");
        Write(folder, Packages + "wp-03-planned-in-index.md", "# WP-03 (geplant)");
        Write(folder, Packages + "wp-04-planned.md", "# WP-04 (geplant)");
        Write(folder, Packages + "wp-05-planned-nowhere.md", "# WP-05 (geplant)");
        Write(folder, Packages + "wp-06-built-only-in-roadmap.md", "# WP-06");

        Assert.Collection(
            PackageProblems(folder.Path),
            p => Assert.StartsWith("docs/work-packages/README.md:4: the row has ", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-03-planned-in-index.md: planned, but in the index", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-05-planned-nowhere.md: planned, but not in docs/roadmap.md", p, StringComparison.Ordinal),
            p => Assert.StartsWith("docs/work-packages/wp-06-built-only-in-roadmap.md: built, but not in the index", p, StringComparison.Ordinal));
    }

    [Fact]
    public void The_link_check_finds_missing_files_and_headings()
    {
        using var folder = new TestFolder();
        Write(folder, "CLAUDE.md", "[docs](docs/a.md)");
        Write(folder, "README.md", "[gone](docs/gone.md)");
        Write(folder, "docs/a.md",
            "# Größe & `Code` – neu",
            "## Twice",
            "## Twice",
            "[self](#größe--code--neu) [second](#twice-1) [up](../README.md) [folder](sub/) [web](https://example.com/x.md)",
            "`[code](nowhere.md)`",
            "```",
            "[fenced](nowhere.md)",
            "```",
            "[no heading](#twice-2)");
        Write(folder, "docs/sub/b.md", "![image](missing.png) [other](../a.md#gone)");

        Assert.Equal(
            [
                "README.md:1: docs/gone.md does not exist.",
                "docs/a.md:9: #twice-2 has no heading.",
                "docs/sub/b.md:1: ../a.md#gone has no heading.",
                "docs/sub/b.md:1: missing.png does not exist.",
            ],
            LinkProblems(folder.Path).Order(StringComparer.Ordinal));
    }

    private static List<string> PackageProblems(string root)
    {
        var problems = new List<string>();
        var index = File.ReadAllLines(Path.Combine(root, Packages, "README.md"));
        var overview = false;
        for (var i = 0; i < index.Length; i++)
        {
            if (index[i].StartsWith("## ", StringComparison.Ordinal))
            {
                overview = index[i].StartsWith("## Übersicht", StringComparison.Ordinal);
            }
            else if (overview && index[i].StartsWith('|') && index[i].Length > MaxRow)
            {
                problems.Add($"{Packages}README.md:{i + 1}: the row has {index[i].Length} characters, at most {MaxRow} – one short line, details and class names belong in the protocol.");
            }
        }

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

    /// <summary>The files directly below <paramref name="prefix"/> that the lines link to.</summary>
    private static HashSet<string> Targets(string[] lines, string prefix) =>
        [.. lines.SelectMany(line => Link().Matches(line)).Select(m => m.Groups["path"].Value)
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
                    var target = path.Length == 0 ? file : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, Uri.UnescapeDataString(path)));
                    if (!Path.Exists(target))
                    {
                        problems.Add($"{name}:{number}: {path} does not exist.");
                    }
                    else if (anchor.Length > 0 && target.EndsWith(".md", StringComparison.Ordinal) && !Anchors(target).Contains(Uri.UnescapeDataString(anchor)))
                    {
                        problems.Add($"{name}:{number}: {path}#{anchor} has no heading.");
                    }
                }
            }
        }

        return problems;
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

    [GeneratedRegex(@"\]\((?<path>[^)\s#]*)(#(?<anchor>[^)\s]+))?\)")]
    private static partial Regex Link();

    [GeneratedRegex("`[^`]*`")]
    private static partial Regex InlineCode();

    [GeneratedRegex("^#{1,6} (?<text>.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex NotInAnchor();
}
