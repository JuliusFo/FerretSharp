using System.Globalization;
using System.Text;
using FerretSharp.Core.Query;

namespace FerretSharp.Core.Oracle;

/// <summary>Why SQL of an agent does not run.</summary>
internal enum AgentSqlRefusal
{
    TooLong,

    /// <summary>Characters other than ASCII and letters with accents, outside comments.</summary>
    Characters,

    /// <summary>A function declared in the query (<c>WITH FUNCTION</c>), or what may be one.</summary>
    OwnFunction,

    /// <summary>An inline external table (<c>FROM EXTERNAL (…)</c>).</summary>
    ExternalTable,

    /// <summary>A package that can run SQL given as text.</summary>
    Package,

    /// <summary>No single plain query (<see cref="StatementGuard.IsQuery"/>).</summary>
    NoQuery,
}

/// <summary>
/// The guard for SQL of agents, which is foreign input (deep review 3.84.0 outside input, OA1 and OA2). Its rules look at words
/// anywhere in the text and do not depend on where the tokenizer or the database ends a literal, a name or a comment: each
/// difference hid a function with an autonomous transaction, which writes, and two attempts to recognize the clause itself were
/// got round. What a literal holds may be put together (<c>'WI' || 'TH'</c>), so what runs SQL from a literal is refused by its name.
/// Not closed: a function of the database user's own that runs text, or writes itself, and a synonym somebody made for such a package
/// under another name (ADR 0058) – what rules that out is a database user with SELECT grants only.
/// </summary>
internal static class AgentSql
{
    /// <summary>Longer SQL is refused before it is looked at.</summary>
    internal const int MaxLength = 200_000;

    // Measured on Oracle 23: DBMS_XMLGEN.NEWCONTEXT takes a query with a function that writes; the others take SQL, OLAP DML or
    // filters as text, call other servers, or are internal ones anybody may execute.
    private static readonly string[] Packages =
        ["DBMS_", "UTL_", "OWA_", "PRVT_", "KUPC$", "KUPD$", "KUPF$", "KUPM$", "KUPP$", "KUPU$", "KUPV$", "KUPW$", "LCR$", "WRI$", "LOGMNR$", "WWV_"];

    /// <summary>The same by their whole name: a prefix would hit names of the user's own. The last four are synonyms Oracle brings along.</summary>
    private static readonly HashSet<string> Named = new(
        [
            "OLAP_TABLE", "OLAP_CONDITION", "OLAP_EXPRESSION", "CUBE_TABLE", "ODM_UTIL", "SQLJUTL", "PRIVATE_JDBC", "SDO_TUNE", "SEM_APIS", "XMLGEN",
            "CTX_QUERY", "CTX_DOC", "CTX_DDL", "CTX_REPORT", "CTX_ADM", "CTX_OUTPUT", "APEX_UTIL", "APEX_EXEC", "APEX_DATA_EXPORT", "HTMLDB_UTIL",
            "HTTPURITYPE", "FTPURITYPE", "URIFACTORY",
            // Of APEX and Spatial, which the database measured does not have: from Oracle's documentation. No prefix "APEX_", its views are data.
            "APEX_ITEM", "HTMLDB_ITEM", "APEX_PLUGIN_UTIL", "APEX_WEB_SERVICE", "APEX_MAIL", "APEX_LDAP", "APEX_COLLECTION",
            "SEM_MATCH", "SDO_RDF_MATCH", "SDO_JOIN", "SDO_SAM",
            "XMLPARSER", "XMLDOM", "XSLPROCESSOR", "ASHVIEWER",
        ], StringComparer.OrdinalIgnoreCase);

    /// <summary>Those that only work on the values given to them.</summary>
    private static readonly HashSet<string> Harmless =
        new(["DBMS_LOB", "DBMS_ROWID", "DBMS_RANDOM", "UTL_RAW", "UTL_MATCH", "UTL_ENCODE", "UTL_I18N"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The text to run, or why there is none. It is the one that was checked: without its comments, which people write in any
    /// characters, but with its hints.
    /// </summary>
    public static (string? Text, AgentSqlRefusal? Refusal) Check(string sql)
    {
        if (sql.Length > MaxLength)
        {
            return (null, AgentSqlRefusal.TooLong);
        }

        var text = WithoutComments(sql).Trim().TrimEnd(';').TrimEnd(); // also one with a comment behind it
        AgentSqlRefusal? refusal = Unaccented(text) is not { } plain ? AgentSqlRefusal.Characters
            : HasWord(plain, "WITH") && HasAnyWord(plain, "FUNCTION", "PROCEDURE") ? AgentSqlRefusal.OwnFunction
            : HasWord(plain, "EXTERNAL") && HasAnyWord(plain, "DIRECTORY", "LOCATION", "ACCESS", "MODIFY") ? AgentSqlRefusal.ExternalTable
            : NamesPackage(plain) ? AgentSqlRefusal.Package
            : StatementGuard.IsQuery(text) && StatementGuard.IsQuery(plain) ? null // FOR ÚPDATE is a lock where the database takes the accent off
            : AgentSqlRefusal.NoQuery;
        return refusal is null ? (text, null) : (null, refusal);
    }

    private static string WithoutComments(string sql)
    {
        var tokens = SqlTokenizer.Tokenize(sql);
        if (!tokens.Any(IsRemark))
        {
            return sql;
        }

        var text = new StringBuilder(sql.Length);
        foreach (var token in tokens)
        {
            if (IsRemark(token))
            {
                text.Append(' ');
            }
            else
            {
                text.Append(sql, token.Start, token.Length);
            }
        }

        return text.ToString();

        // "/*+" and "--+" are hints.
        bool IsRemark(SqlToken token) => token.Kind == SqlTokenKind.Comment && !(token.Length > 2 && sql[token.Start + 2] == '+');
    }

    /// <summary>The text with <c>ä</c> as <c>a</c>, as an ASCII database would read it; null if it holds anything but ASCII and such letters.</summary>
    /// <remarks>No character set makes a quote, a comment or a letter of those; of others some do (<c>ℚ</c> becomes <c>Q</c>).</remarks>
    private static string? Unaccented(string sql)
    {
        if (sql.All(char.IsAscii))
        {
            return sql;
        }

        var plain = new StringBuilder(sql.Length);
        foreach (var c in sql)
        {
            if (char.IsAscii(c))
            {
                plain.Append(c);
            }
            else if (!char.IsSurrogate(c) && c.ToString().Normalize(NormalizationForm.FormD) is [var letter, .. var marks] && char.IsAsciiLetter(letter)
                     && marks.All(m => char.GetUnicodeCategory(m) == UnicodeCategory.NonSpacingMark))
            {
                plain.Append(letter);
            }
            else if (c == 'ß')
            {
                plain.Append("ss");
            }
            else
            {
                return null;
            }
        }

        return plain.ToString();
    }

    private static bool HasAnyWord(string text, params ReadOnlySpan<string> words)
    {
        foreach (var word in words)
        {
            if (HasWord(text, word))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The word on its own. Not as the end or part of a name (<c>job_function</c>); a letter or digit before it counts all the same, as a
    /// number may end there (<c>1dWITH</c>).
    /// </summary>
    private static bool HasWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            if ((i + word.Length == text.Length || !IsNameChar(text[i + word.Length])) && !(i > 0 && text[i - 1] is '_' or '$' or '#'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NamesPackage(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!IsNameChar(text[i]))
            {
                continue;
            }

            var start = i;
            while (i < text.Length && IsNameChar(text[i]))
            {
                i++;
            }

            var name = text[start..i];
            // Behind a digit a number may end anywhere (1fDBMS_XMLGEN, 1.fDBMS_XMLGEN).
            if (char.IsAsciiDigit(name[0]) || BehindNumber(text, start)
                    ? Packages.Concat(Named).Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase))
                    : Named.Contains(name) || (!Harmless.Contains(name) && Packages.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a number and its point stand right before <paramref name="start"/>; <c>t1.</c> is none.</summary>
    private static bool BehindNumber(string text, int start)
    {
        if (start == 0 || text[start - 1] != '.')
        {
            return false;
        }

        var first = start - 1;
        while (first > 0 && IsNameChar(text[first - 1]))
        {
            first--;
        }

        return char.IsAsciiDigit(text[first]);
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '#';
}
