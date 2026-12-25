using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.Links;

/// <summary>
/// The redirect page for links on GitHub Pages (ADR 0026, addendum): it must take every link FerretSharp writes, open
/// exactly <see cref="TableLink.UriStart"/> plus the part after <c>#</c>, and keep its strict CSP in step with its code.
/// </summary>
public sealed class LinkPageTests
{
    private static string Page(string path) => File.ReadAllText(Path.Combine(Repository.Root, "pages", path));

    private static string Hash(string text) => "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The check the page runs on the part after <c>#</c>, taken from the page itself (JS and .NET read it alike).</summary>
    private static Regex PageCheck()
    {
        var literal = Regex.Match(Page("open/index.html"), @"&& /(?<pattern>\^v=.*?\$)/\.test\(parameters\)").Groups["pattern"].Value;
        Assert.NotEmpty(literal);
        return new Regex(literal, RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void The_page_is_where_links_point_and_opens_the_same_link()
    {
        var page = Page("open/index.html");

        Assert.EndsWith("/open/", TableLink.WebPage, StringComparison.Ordinal); // pages/open/index.html
        Assert.Contains($"const link = \"{TableLink.UriStart}\" + parameters;", page, StringComparison.Ordinal);
        Assert.Contains($"parameters.length <= {TableLink.MaxLength}", page, StringComparison.Ordinal);
        Assert.Contains($"hidden = link.length <= {TableLink.LongLength};", page, StringComparison.Ordinal); // where copying notes it, too (3.84.0, OL3)
        Assert.Contains("<a href=\"../de/impressum.html\">Impressum</a> · <a href=\"../de/datenschutz.html\">Datenschutz</a>", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_strict_policy_names_the_pages_own_script_and_style()
    {
        var page = Page("open/index.html");
        var policy = Policy(page);

        Assert.StartsWith("default-src 'none';", policy, StringComparison.Ordinal);
        foreach (Match block in Regex.Matches(page, "<(?<tag>script|style)>(?<code>.*?)</\\k<tag>>", RegexOptions.Singleline))
        {
            Assert.Contains($"{block.Groups["tag"].Value}-src '{Hash(block.Groups["code"].Value)}'", policy, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch("<(script|link|img|iframe)[^>]+(src|href)=", page); // nothing loaded from anywhere
    }

    /// <summary>
    /// The landing pages share the origin with the redirect page, which reads the values of every link clicked: no script
    /// at all, nothing from another origin, only the screenshots and the icon that <c>pages.yml</c> copies into <c>img/</c>.
    /// The policy holds only from its meta tag on, so nothing but the plain head stands before it (review of the landing
    /// page: an image there, or a favicon from elsewhere, would have passed).
    /// </summary>
    [Theory]
    [InlineData("index.html")]
    [InlineData("de/index.html")]
    [InlineData("imprint.html")]
    [InlineData("privacy.html")]
    [InlineData("de/impressum.html")]
    [InlineData("de/datenschutz.html")]
    public void The_landing_pages_run_no_script_and_load_only_their_own_images(string path)
    {
        const RegexOptions Ignore = RegexOptions.IgnoreCase;
        var page = Page(path);
        var style = Assert.Single(Regex.Matches(page, "<style>(?<code>.*?)</style>", RegexOptions.Singleline)).Groups["code"].Value;

        Assert.Matches("^<!doctype html>\n<html lang=\"(en|de)\">\n<head>\n<meta charset=\"utf-8\">\n"
            + "<meta name=\"viewport\" content=\"[^\"<>]*\">\n<meta name=\"referrer\" content=\"no-referrer\">\n"
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"[^\"]*\">\n", page);
        Assert.Equal($"default-src 'none'; style-src '{Hash(style)}'; img-src 'self'; base-uri 'none'; form-action 'none'", Policy(page));
        Assert.DoesNotMatch(new Regex("<(script|iframe|object|embed|form|base|frame)[\\s>/]", Ignore), page);
        Assert.DoesNotMatch(new Regex("\\son[a-z]+\\s*=", Ignore), page); // no inline event handlers
        Assert.Matches("href=\"(\\.\\./)?(de/)?(impressum|imprint)\\.html\"", page); // legal notice and privacy one click away
        Assert.Matches("href=\"(\\.\\./)?(de/)?(datenschutz|privacy)\\.html\"", page);
        foreach (Match link in Regex.Matches(page, "<link\\b(?<attributes>[^>]*)>", Ignore))
        {
            Assert.Matches("^ (rel=\"canonical\"|rel=\"alternate\" hreflang=\"(en|de)\") href=\"https://juliusfo\\.github\\.io/FerretSharp/(de/)?\"$"
                + "|^ rel=\"icon\" href=\"(\\.\\./)?img/ferretsharp-256\\.png\"$", link.Groups["attributes"].Value);
        }

        foreach (Match source in Regex.Matches(page, "\\s(src|srcset|data|poster|background)\\s*=\\s*(?<quote>[\"']?)(?<url>[^\"'\\s>]*)\\k<quote>", Ignore))
        {
            Assert.Matches("^(\\.\\./)?img/[a-z0-9-]+\\.png$", source.Groups["url"].Value);
        }

        Assert.Contains("cp docs/images/*.png tools/icon/ferretsharp-256.png pages/img/",
            File.ReadAllText(Path.Combine(Repository.Root, ".github", "workflows", "pages.yml")), StringComparison.Ordinal);
        var images = Regex.Matches(page, "img/(?<file>[a-z0-9-]+\\.png)").Select(m => m.Groups["file"].Value).Distinct().ToList();
        Assert.NotEmpty(images);
        foreach (var image in images) // what that line copies, and nothing else
        {
            Assert.True(image == "ferretsharp-256.png" || File.Exists(Path.Combine(Repository.Root, "docs", "images", image)),
                $"img/{image} is not published");
        }
    }

    private static string Policy(string page) =>
        Regex.Match(page, "Content-Security-Policy\" content=\"(?<policy>[^\"]+)\"").Groups["policy"].Value;

    [Fact]
    public void The_page_takes_every_link_FerretSharp_writes_and_nothing_else()
    {
        var check = PageCheck();
        var profile = new ConnectionProfile(Guid.NewGuid(), "ERP Test (lesend) ä", ConnectionKind.Test,
            new HostPortAddress("db01.firma.local", 1521, "ERP_TEST", null), "reader", null, true);
        var link = TableLink.For(profile, new("ERP", "AUFTRAG"), [
            FilterCondition.Of("NOTIZ", FilterOperator.Contains, "100% #1 & a,b \"x\" <y> 'z' ü€😀"),
            FilterCondition.Of("STATUS", FilterOperator.In, "OFFEN", "NEU"),
            FilterCondition.Of("ERSTELLT", FilterOperator.Between, "1.10.2026", "31.10.2026"),
            FilterCondition.Of("ERLEDIGT", FilterOperator.IsNull),
            FilterCondition.Over(new(RelationMatch.Has, [new("LAGER", "Pos ä", true, ["ID"], ["AUFTRAG_ID"])], // WP-80: r, h and i
                [FilterCondition.Of("MENGE", FilterOperator.Gt, "5"), FilterCondition.Of("ART", FilterOperator.IsNull) with { Group = new(1, FilterGroupKind.Any) }])),
        ], [new SortSpec("ERSTELLT", true)], TabMode.Constraints);
        var sid = TableLink.For(profile with { Address = new HostPortAddress("db01", 1521, null, "ERP") }, new("ERP", "AUFTRAG"), [], [], TabMode.Data);

        Assert.Matches(check, new Uri(link.ToWebUri()).Fragment[1..]);
        Assert.Matches(check, new Uri(sid.ToWebUri()).Fragment[1..]); // a descriptor with parentheses and =, all escaped
        Assert.DoesNotMatch(check, "v=1&s=ERP&t=A\"><script>");
        Assert.DoesNotMatch(check, "v=1&s=ERP&t=A#more");
        Assert.DoesNotMatch(check, "javascript:alert(1)");
        Assert.DoesNotMatch(check, "");
    }
}
