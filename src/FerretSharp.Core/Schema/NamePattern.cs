namespace FerretSharp.Core.Schema;

/// <summary>
/// Names matched against patterns with <c>*</c> for any characters (none too), case ignored: the report's exceptions
/// (<c>AUD_*</c>) and the columns hidden from agents (<c>*.EMAIL</c>). Review 3.75.0, B4: the second had a regex per pattern
/// with its own timeout and other limits.
/// </summary>
public static class NamePattern
{
    /// <summary>
    /// <paramref name="name"/> fits <paramref name="pattern"/> as a whole. Greedy with one fallback point – linear in practice,
    /// never exponential (a pattern is foreign input: a shared file, an imported connection).
    /// </summary>
    public static bool Fits(string pattern, string name)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(name);
        int p = 0, n = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = n;
            }
            else if (p < pattern.Length && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))
            {
                p++;
                n++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                n = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
