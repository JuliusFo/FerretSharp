using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// Names for a tooltip: the first ones and how many more there are. A central table is referenced by hundreds, and the tooltip covered the
/// screen (deep review 3.84.0 relations, A28).
/// </summary>
public static class NameList
{
    public const int Shown = 20;

    public static string Of(IEnumerable<string> names, string separator = ", ")
    {
        List<string> all = [.. names];
        return all.Count <= Shown ? string.Join(separator, all)
            : string.Join(separator, all.Take(Shown).Append(TextFormat.Format(CommonText.Names_More, all.Count - Shown)));
    }
}
