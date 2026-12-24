using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.UI.State;

/// <summary>How the places in the app's code that sent a statement read (WP-45).</summary>
public static class CallerRows
{
    /// <summary>Places shown before "N more", as for the candidates (<see cref="CodeOriginRows.Initial"/>).</summary>
    public const int Initial = 5;

    /// <summary><c>OrderService.GetOpen</c>; a property by its name (<c>Customer.Orders</c>), a constructor as <c>new Import</c>.</summary>
    public static string Name(CodeFrame frame)
    {
        var type = ClrModelMapping.ShortName(frame.Type);
        return frame.Method is ".ctor" or ".cctor" ? $"new {type}"
            : frame.Method.StartsWith("get_", StringComparison.Ordinal) || frame.Method.StartsWith("set_", StringComparison.Ordinal) ? $"{type}.{frame.Method[4..]}"
            : $"{type}.{frame.Method}";
    }

    /// <summary><c>OrderService.cs:142</c>; empty without a PDB.</summary>
    public static string Location(CodeFrame frame) =>
        frame.Document is not { } document ? ""
        : document[(document.LastIndexOfAny(['/', '\\']) + 1)..] + (frame.Line is { } line ? $":{line}" : "");

    /// <summary>The places of the same statement text sent in several ways (LINQ and lazy loading), together.</summary>
    public static IReadOnlyList<StatementCaller> Merged(IEnumerable<StatementTotals> statements) =>
        [.. statements.SelectMany(s => s.Callers).OrderByDescending(c => c.Count)];
}
