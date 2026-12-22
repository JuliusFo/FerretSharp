namespace FerretSharp.Testing;

/// <summary>
/// A test that looks for violations and names each: fails with all of them in full. <c>Assert.Empty</c> cuts every entry
/// off after 50 characters – often the reason, or what was found – and shows five.
/// </summary>
internal static class Findings
{
    public static void AssertNone(IReadOnlyCollection<string> findings) =>
        Assert.True(findings.Count == 0, string.Join('\n', findings));
}
