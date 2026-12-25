using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Common;

/// <summary>
/// A field that takes every key binds with <c>@bind:event="oninput"</c>, not with <c>value</c> and <c>@oninput</c>: without
/// a binding Blazor's render tree does not know what was typed, so the render for one key writes that key's text into a
/// field that already shows the next one – fast typing loses characters (found end to end at the variable field, R17).
/// bUnit has no browser field that runs ahead of the renderer, so the source is read.
/// </summary>
public sealed partial class TypedFieldTests
{
    /// <summary>Fields that may keep <c>value</c> and <c>@oninput</c>: file, element and why.</summary>
    private static readonly (string File, string Element, string Reason)[] s_exceptions =
    [
        ("FormFieldView.razor", "select", "a list has no typed text: dom.js typeInLists picks a member and raises input with its value"),
    ];

    [Fact]
    public void A_field_that_takes_every_key_is_bound()
    {
        var bound = 0;
        var found = new List<(string File, string Element, int Line)>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI"), "*.razor", SearchOption.AllDirectories))
        {
            // Comments go, their line breaks stay: the line numbers below are the file's.
            var source = Comment().Replace(File.ReadAllText(file), m => new string('\n', m.Value.Count(c => c == '\n')));
            foreach (Match tag in FieldTag().Matches(source))
            {
                bound += tag.Value.Contains("@bind:event=\"oninput\"", StringComparison.Ordinal) ? 1 : 0;
                if (ValueAttribute().IsMatch(tag.Value) && tag.Value.Contains("@oninput=", StringComparison.Ordinal))
                {
                    found.Add((Path.GetFileName(file), tag.Groups[1].Value, source.AsSpan(0, tag.Index).Count('\n') + 1));
                }
            }
        }

        Assert.True(bound > 40, $"Only {bound} bound fields found: the search no longer reads the markup.");
        Assert.All(s_exceptions, e => Assert.Single(found, f => (f.File, f.Element) == (e.File, e.Element))); // one that is gone leaves the list
        Findings.AssertNone(
        [
            .. found.Where(f => !s_exceptions.Any(e => (e.File, e.Element) == (f.File, f.Element)))
                .Select(f => $"{f.File}:{f.Line}: <{f.Element}> with value and @oninput – use @bind:event=\"oninput\" with @bind or @bind:get/@bind:set"),
        ]);
    }

    /// <summary>A whole start tag, also over several lines; a <c>&gt;</c> within an attribute (<c>e => …</c>) does not end it.</summary>
    [GeneratedRegex(@"<(input|textarea|select)\b(?:[^"">]|""[^""]*"")*>")]
    private static partial Regex FieldTag();

    [GeneratedRegex(@"\svalue=")]
    private static partial Regex ValueAttribute();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex Comment();
}
