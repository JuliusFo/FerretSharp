using System.Text;
using FerretSharp.Core.Query;

namespace FerretSharp.Core.Ddl;

/// <summary>
/// DDL without the object's own schema ("Without owner" in the DDL view and in the table designer's script): for running it
/// under another owner.
/// <c>DBMS_METADATA</c> can leave the schema out only through <c>SET_TRANSFORM_PARAM</c> – PL/SQL, which the read path
/// refuses (ADR 0006) – so the text it returned loses it afterwards.
/// </summary>
public static class DdlOwner
{
    /// <summary>
    /// <paramref name="ddl"/> without <c>"OWNER".</c> wherever the quoted <paramref name="owner"/> is directly followed by a
    /// dot and starts the name, as <c>DBMS_METADATA</c> and <see cref="OracleDdl"/> write every name: in
    /// <c>"SHOP"."SHOP"."NEXTVAL"</c> only the schema goes, the sequence SHOP stays, and so does <c>"OTHER"."SHOP"</c>.
    /// String literals and comments stay as they are, and so do other schemas (a foreign key into another schema still
    /// needs it) and unquoted names in view or trigger source – <c>HR.X</c> there may as well be a table alias called HR.
    /// </summary>
    public static string Omit(string ddl, string owner)
    {
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentException.ThrowIfNullOrEmpty(owner);
        var tokens = SqlTokenizer.Tokenize(ddl);
        var text = new StringBuilder(ddl.Length);
        var copied = 0;
        var afterDot = false;
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!afterDot && token.Kind == SqlTokenKind.QuotedIdentifier && string.Equals(token.Value, owner, StringComparison.Ordinal)
                && tokens[i + 1].IsSymbol("."))
            {
                text.Append(ddl, copied, token.Start - copied);
                copied = tokens[i + 1].End;
                i++;
                afterDot = true;
            }
            else if (token.Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment))
            {
                afterDot = token.IsSymbol(".");
            }
        }

        return copied == 0 ? ddl : text.Append(ddl, copied, ddl.Length - copied).ToString();
    }

    /// <summary>
    /// An expression of the dictionary (default, check, index, virtual column) for another schema: <paramref name="owner"/> as
    /// the first part of a name, quoted or not, becomes <paramref name="to"/> – <c>"ERP"."SEQ"."NEXTVAL"</c> as Oracle keeps a
    /// sequence default. <c>SHOP.NEXTVAL</c> is a sequence called like the schema and stays. Literals and comments stay.
    /// </summary>
    public static string Replace(string expression, string owner, string to)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentException.ThrowIfNullOrEmpty(owner);
        if (string.Equals(owner, to, StringComparison.Ordinal) || !expression.Contains('.', StringComparison.Ordinal))
        {
            return expression;
        }

        var tokens = SqlTokenizer.Significant(expression);
        var text = new StringBuilder(expression.Length);
        var copied = 0;
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (IsSchema(tokens, i, owner))
            {
                text.Append(expression, copied, tokens[i].Start - copied).Append(OracleDdl.Q(to));
                copied = tokens[i].End;
            }
        }

        return copied == 0 ? expression : text.Append(expression, copied, expression.Length - copied).ToString();
    }

    /// <summary>The token at <paramref name="i"/> is <paramref name="owner"/> as the schema of a name: its first part, and what follows is no pseudo column of a sequence.</summary>
    internal static bool IsSchema(IReadOnlyList<SqlToken> tokens, int i, string owner)
    {
        var token = tokens[i];
        var names = token.Kind == SqlTokenKind.QuotedIdentifier && string.Equals(token.Value, owner, StringComparison.Ordinal)
            || token.Kind == SqlTokenKind.Word && string.Equals(token.Value.ToUpperInvariant(), owner, StringComparison.Ordinal);
        return names && i + 2 < tokens.Count && tokens[i + 1].IsSymbol(".") && (i == 0 || !tokens[i - 1].IsSymbol("."))
            && !(tokens[i + 2].Value.ToUpperInvariant() is "NEXTVAL" or "CURRVAL" && !(i + 3 < tokens.Count && tokens[i + 3].IsSymbol(".")));
    }

    /// <summary>
    /// <paramref name="ddl"/> still names <paramref name="owner"/> without quotes before a name (<c>SHOP.KUNDE</c>), as the
    /// first part of it – what <see cref="Omit"/> leaves in the source of a trigger or view, an audit trigger from its
    /// template among them. A script without owner warns of it: it does not yet run under another owner as it stands.
    /// Literals and comments do not count; neither does an owner that Oracle would never read unquoted (<c>Shop</c>).
    /// </summary>
    public static bool RemainsUnquoted(string ddl, string owner)
    {
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentException.ThrowIfNullOrEmpty(owner);
        var tokens = SqlTokenizer.Significant(ddl);
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Kind == SqlTokenKind.Word && string.Equals(tokens[i].Value.ToUpperInvariant(), owner, StringComparison.Ordinal)
                && tokens[i + 1].IsSymbol(".") && (i == 0 || !tokens[i - 1].IsSymbol(".")))
            {
                return true;
            }
        }

        return false;
    }
}
