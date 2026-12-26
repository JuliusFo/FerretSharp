using System.Text;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// Rows as C# (WP-15): object initializers of the entity (<c>var kunde = new Kunde { … };</c>, several rows as a list with a
/// collection expression) or an EF Core seed (<c>builder.HasData(…)</c>). Values through <see cref="CSharpCode"/>; NULL
/// values are left out (with a comment where the property is not nullable), navigations are never set (their FK properties are). Columns without a property and values
/// without a C# form become comments, and the warnings name them. Object initializers leave out what the database fills
/// itself and refuses a value for – identity GENERATED ALWAYS (ORA-32795), virtual columns –, as "Copy as INSERT" does;
/// a seed keeps them (<c>HasData</c> needs the key). A row of a join entity without a class is a
/// <c>Dictionary&lt;string, object&gt;</c>, as <c>db.Set&lt;…&gt;("ArtikelTag").Add(…)</c> takes it.
/// </summary>
public static class CSharpRows
{
    private const string Indent = "    ";

    private const string PropertyBag = "Dictionary<string, object>";

    /// <summary>Why the rows of a table cannot be written as objects; null if they can.</summary>
    public static string? InitializersUnavailable(TablePresentation presentation) => presentation.Entity switch
    {
        null => LinqFilter.Unavailable(presentation),
        { Entity.IsAbstract: true } => TextFormat.Format(ClrModelText.EntityAbstract, presentation.EntityName), // CS0144
        _ => null,
    };

    /// <summary>Why the rows of a table cannot be seeded; null if they can.</summary>
    public static string? HasDataUnavailable(TablePresentation presentation) => presentation.Entity switch
    {
        null or { Entity.IsAbstract: true } => InitializersUnavailable(presentation),
        { Entity.PrimaryKey.Count: 0 } => ClrModelText.HasDataNoKey,
        { Entity.Table: null } => ClrModelText.HasDataNoTable,
        { Entity.IsOwned: true } => ClrModelText.HasDataOwned,
        _ => null,
    };

    /// <summary>One row: <c>var kunde = new Kunde { … };</c>; several: <c>List&lt;Kunde&gt; kunden = [ new() { … }, … ];</c>.</summary>
    public static ExportText Initializers(TablePresentation presentation, IReadOnlyList<RowData> rows)
    {
        if (InitializersUnavailable(presentation) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var (entity, type, notes) = Prepare(presentation);
        var form = type == PropertyBag ? RowForm.Dictionary : RowForm.Entity;
        var text = new StringBuilder();
        if (rows.Count == 1)
        {
            text.Append("var ").Append(CSharpCode.LocalName(entity)).Append(" = new ").Append(type).Append("\r\n");
            AppendBody(text, presentation, rows[0], "", form, notes, withGenerated: false);
            text.Append(";");
        }
        else
        {
            text.Append("List<").Append(type).Append("> ").Append(ListName(presentation, entity)).Append(" =\r\n[\r\n");
            foreach (var row in rows)
            {
                text.Append(Indent).Append("new()\r\n");
                AppendBody(text, presentation, row, Indent, form, notes, withGenerated: false);
                text.Append(",\r\n");
            }

            text.Append("];");
        }

        return new ExportText(text.ToString(), rows.Count, notes.ToList());
    }

    /// <summary>
    /// <c>builder.HasData(new Kunde { … }, …);</c> for an <c>IEntityTypeConfiguration</c>. Rows with values of shadow
    /// properties become anonymous objects, the only way EF accepts those.
    /// </summary>
    public static ExportText HasData(TablePresentation presentation, IReadOnlyList<RowData> rows)
    {
        if (HasDataUnavailable(presentation) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var (_, type, notes) = Prepare(presentation);
        var text = new StringBuilder("builder.HasData(");
        for (var i = 0; i < rows.Count; i++)
        {
            var anonymous = HasShadowValues(presentation, rows[i]);
            text.Append(i == 0 ? "\r\n" : ",\r\n").Append(Indent).Append(anonymous ? "new" : "new " + type).Append("\r\n");
            AppendBody(text, presentation, rows[i], Indent, anonymous ? RowForm.Anonymous : RowForm.Entity, notes, withGenerated: true);
        }

        text.Append(");");
        return new ExportText(text.ToString(), rows.Count, notes.ToList());
    }

    /// <summary>The C# value of a single cell (<c>Kundenart.Gewerbe</c>); a problem if the column has no property or the value no C# form.</summary>
    public static CSharpValue Cell(TablePresentation presentation, int column, object? raw) =>
        presentation.PropertyOf(column) is { } property
            ? CSharpCode.Value(property, presentation.ValuesOf(column), presentation.Details.Columns[column], raw)
            : CSharpValue.Fails(TextFormat.Format(ClrModelText.CellNoProperty, presentation.Details.Columns[column].Name));

    /// <summary>The entity's name, for variables, and its type as C# writes it (<c>Entry&lt;int&gt;</c>).</summary>
    private static (string Entity, string Type, Notes Notes) Prepare(TablePresentation presentation) =>
        (presentation.EntityName!, presentation.Entity!.Entity.SetType ?? presentation.EntityName!, new Notes());

    private enum RowForm
    {
        /// <summary>An object of the entity's class.</summary>
        Entity,

        /// <summary>An anonymous object of a seed: shadow properties can be set, nothing is required.</summary>
        Anonymous,

        /// <summary>A join entity without a class: its properties are entries (<c>["ArtikelId"] = 1</c>).</summary>
        Dictionary,
    }

    /// <summary><c>kunden</c> from the DbSet, else <c>kundeList</c>.</summary>
    private static string ListName(TablePresentation presentation, string entity) =>
        presentation.Entity!.Entity.DbSet is { } dbSet && dbSet != entity ? CSharpCode.LocalName(dbSet) : CSharpCode.LocalName(entity + "List");

    private static bool HasShadowValues(TablePresentation presentation, RowData row)
    {
        for (var i = 0; i < presentation.Details.Columns.Count; i++)
        {
            if (row.Values[i] is not (null or DBNull) && presentation.IsEntityProperty(i) && presentation.PropertyOf(i)!.IsShadow)
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="withGenerated">Also columns the database fills itself (identity GENERATED ALWAYS, virtual): a seed's key.</param>
    private static void AppendBody(
        StringBuilder text, TablePresentation presentation, RowData row, string indent, RowForm form, Notes notes, bool withGenerated)
    {
        var loose = form != RowForm.Entity; // no property of a class behind a member
        var inner = indent + Indent;
        // An anonymous object has nothing to require (CS9035 otherwise; deep review 3.84.0 code-write, GD19).
        var required = new List<string>(loose ? [] : presentation.Entity!.Entity.RequiredMembers ?? []);
        text.Append(indent).Append("{\r\n");
        for (var i = 0; i < presentation.Details.Columns.Count; i++)
        {
            var raw = row.Values[i];
            var column = presentation.Details.Columns[i];
            if (!withGenerated && (column.IdentityAlways || column.IsVirtual))
            {
                continue;
            }

            if (raw is null or DBNull)
            {
                // The object holds 0 or "" then, and a seed writes that (deep review 3.84.0 code-write, GD5).
                if (presentation.IsEntityProperty(i) && presentation.PropertyOf(i) is { Nullable: false } never)
                {
                    text.Append(inner).Append(CSharpCode.Comment($"{never.Name}: {ClrModelText.NullNotNullable}")).Append("\r\n");
                    notes.Add(never.Name, ClrModelText.NullNotNullable);
                }
                else if (presentation.IsEntityProperty(i) && presentation.PropertyOf(i) is { } optional && required.Remove(optional.Name))
                {
                    text.Append(inner).Append(CSharpCode.Identifier(optional.Name)).Append(" = null,\r\n");
                }

                continue;
            }

            if (presentation.PropertyOf(i) is not { } property)
            {
                text.Append(inner).Append(CSharpCode.Comment(TextFormat.Format(ClrModelText.CommentNoProperty, column.Name, CSharpCode.Shown(column, raw))))
                    .Append("\r\n");
                notes.Add(column.Name, ClrModelText.NoProperty);
                continue;
            }

            if (!presentation.IsEntityProperty(i))
            {
                text.Append(inner)
                    .Append(CSharpCode.Comment(TextFormat.Format(ClrModelText.CommentOtherEntity, column.Name, CSharpCode.Shown(column, raw), property.Name)))
                    .Append("\r\n");
                notes.Add(column.Name, TextFormat.Format(ClrModelText.NoteOtherEntity, property.Name));
                continue;
            }

            var value = CSharpCode.Value(property, presentation.ValuesOf(i), column, raw);
            if (value.Code is null)
            {
                text.Append(inner).Append(CSharpCode.Comment($"{property.Name}: {value.Problem}")).Append("\r\n");
                notes.Add(property.Name, value.Problem!);
                continue;
            }

            if (property.IsShadow && !loose)
            {
                text.Append(inner).Append(CSharpCode.Comment(TextFormat.Format(ClrModelText.CommentShadowProperty, property.Name, value.Code)))
                    .Append("\r\n");
                notes.Add(property.Name, ClrModelText.NoteShadowProperty);
                continue;
            }

            // An anonymous object and an entry keep the literal's own type, and EF takes no int for a long (deep review 3.84.0 code-write, GD7; measured).
            var cast = loose && property.ClrType is "long" or "short" or "byte" or "sbyte" or "ushort" or "uint" or "ulong" or "double" ? $"({property.ClrType})" : "";
            required.Remove(property.Name);
            text.Append(inner).Append(form == RowForm.Dictionary ? $"[{CSharpCode.String(property.Name)}]" : CSharpCode.Identifier(property.Name)).Append(" = ").Append(cast).Append(value.Code).Append(",\r\n");
        }

        foreach (var name in required)
        {
            text.Append(inner).Append(CSharpCode.Comment($"{name}: {ClrModelText.NoteRequiredMember}")).Append("\r\n");
            notes.Add(name, ClrModelText.NoteRequiredMember);
        }

        text.Append(indent).Append('}');
    }

    /// <summary>What did not make it into the code, counted per member and reason.</summary>
    private sealed class Notes
    {
        private readonly Dictionary<(string Member, string Reason), int> _counts = [];

        public void Add(string member, string reason) => _counts[(member, reason)] = _counts.GetValueOrDefault((member, reason)) + 1;

        public List<string> ToList()
        {
            const int max = 8;
            var notes = _counts.Take(max)
                .Select(kv => kv.Value > 1
                    ? TextFormat.Format(ClrModelText.NoteAsCommentRows, kv.Key.Member, kv.Key.Reason, kv.Value)
                    : TextFormat.Format(ClrModelText.NoteAsComment, kv.Key.Member, kv.Key.Reason))
                .ToList();
            if (_counts.Count > max)
            {
                notes.Add(TextFormat.Format(ClrModelText.NotesMore, _counts.Count - max));
            }

            return notes;
        }
    }
}
