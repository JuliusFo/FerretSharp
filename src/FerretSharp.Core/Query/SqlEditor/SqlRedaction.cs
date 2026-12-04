using System.Text;

namespace FerretSharp.Core.Query;

/// <summary>
/// Passwords in a statement's text – <c>CREATE/ALTER USER … IDENTIFIED BY</c>, a database link's
/// <c>CONNECT TO … IDENTIFIED BY</c> – masked before the text goes into the log or the SQL history (review 3.31.0, A10).
/// Bind values are masked elsewhere (<see cref="BindValues"/>); this is about the text itself.
/// </summary>
public static class SqlRedaction
{
    public const string Mask = "***";

    /// <summary>
    /// The text with what follows <c>IDENTIFIED BY</c> masked – also <c>IDENTIFIED BY VALUES '…'</c> and the old password
    /// after <c>REPLACE</c>; unchanged if there is none.
    /// </summary>
    public static string Redact(string sql)
    {
        if (sql.IndexOf("IDENTIFIED", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return sql;
        }

        var tokens = SqlTokenizer.Significant(sql);
        var secrets = new List<SqlToken>();
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (!tokens[i].IsWord("IDENTIFIED") || !tokens[i + 1].IsWord("BY"))
            {
                continue;
            }

            var at = tokens[i + 2].IsWord("VALUES") && i + 3 < tokens.Count ? i + 3 : i + 2;
            secrets.Add(tokens[at]);
            if (at + 2 < tokens.Count && tokens[at + 1].IsWord("REPLACE"))
            {
                secrets.Add(tokens[at + 2]);
            }
        }

        var text = new StringBuilder(sql);
        foreach (var secret in secrets.OrderByDescending(t => t.Start))
        {
            text.Remove(secret.Start, secret.Length).Insert(secret.Start, Mask);
        }

        return text.ToString();
    }

    /// <summary>
    /// The text with every string literal (also <c>N'…'</c>, <c>q'[…]'</c>) as <c>'***'</c>: what the log keeps of a Prod
    /// statement (decision of the user, review 3.40.0, SE-6) – a value written into the SQL text is a value as much as a
    /// bind. The SQL history keeps them; it stays on this machine like the workspace files.
    /// </summary>
    public static string WithoutLiterals(string sql)
    {
        if (!sql.Contains('\''))
        {
            return sql;
        }

        var text = new StringBuilder(sql);
        foreach (var literal in SqlTokenizer.Tokenize(sql).Where(t => t.Kind == SqlTokenKind.Text).Reverse())
        {
            text.Remove(literal.Start, literal.Length).Insert(literal.Start, $"'{Mask}'");
        }

        return text.ToString();
    }

    /// <summary>
    /// The text for agents (WP-99 M4): every string literal as <c>'***'</c>, every comment as <c>/* *** */</c> – a comment
    /// carries what an app wrote into it (EF Core's <c>TagWith</c>, <c>TagWithCallSite</c> with a path under the user's
    /// profile, sqlcommenter's host; review of M4) – and with <paramref name="numbers"/> every number as <c>***</c> (a
    /// connection that hides columns: a number can be a value of one). A comment that runs to the end, also a cut one, is
    /// masked to the end.
    /// </summary>
    public static string WithoutValues(string sql, bool numbers)
    {
        if (!sql.Contains('\'') && !sql.Contains("--", StringComparison.Ordinal) && !sql.Contains("/*", StringComparison.Ordinal) && !numbers)
        {
            return sql;
        }

        var text = new StringBuilder(sql);
        foreach (var token in SqlTokenizer.Tokenize(sql).Reverse())
        {
            var mask = token.Kind switch
            {
                SqlTokenKind.Text => $"'{Mask}'",
                SqlTokenKind.Comment => $"/* {Mask} */",
                SqlTokenKind.Number when numbers => Mask,
                _ => null,
            };
            if (mask is not null)
            {
                text.Remove(token.Start, token.Length).Insert(token.Start, mask);
            }
        }

        return text.ToString();
    }
}
