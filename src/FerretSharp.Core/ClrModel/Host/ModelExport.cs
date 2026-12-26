// The model of a user's EF Core project as FerretSharp.ModelHost writes it (ADR 0009). This file is compiled into both
// FerretSharp.Core and FerretSharp.ModelHost (net8.0, C# 12), so it stays plain: records and System.Text.Json only.
using System.Text.Json;

namespace FerretSharp.Core.ClrModel;

/// <summary>Result of one ModelHost run: the model or what went wrong.</summary>
public sealed record ModelHostResult(ModelExport? Model, ModelHostError? Error)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>
    /// Prefix of a progress line on the host's stdout (<c>##ferretsharp-progress Building the model</c>); other output (the
    /// project's own console writes) is ignored.
    /// </summary>
    public const string ProgressPrefix = "##ferretsharp-progress ";
}

/// <param name="Kind">One of <see cref="ModelHostErrorKind"/>.</param>
/// <param name="Detail">Technical detail (exception type and stack, inner exceptions) for the log and "Details".</param>
public sealed record ModelHostError(string Kind, string Message, string? Detail = null);

public static class ModelHostErrorKind
{
    public const string Arguments = "Arguments";
    public const string AssemblyNotLoadable = "AssemblyNotLoadable";
    public const string NoContext = "NoContext";
    public const string SeveralContexts = "SeveralContexts";
    public const string NoProvider = "NoProvider";
    public const string ConstructorNeedsServices = "ConstructorNeedsServices";

    /// <summary>The LINQ console cannot hand its interceptors to the context (no constructor taking DbContextOptions).</summary>
    public const string ConsoleNeedsOptions = "ConsoleNeedsOptions";
    public const string ContextCreationFailed = "ContextCreationFailed";
    public const string ModelBuildFailed = "ModelBuildFailed";

    /// <summary>The project's code reaches for a database while its model is read: stopped (deep review 3.84.0 clr-model, MG-2).</summary>
    public const string ModelNeedsDatabase = "ModelNeedsDatabase";
    public const string Unexpected = "Unexpected";
}

/// <param name="EfVersion">Informational version of Microsoft.EntityFrameworkCore as loaded, e.g. <c>8.0.11</c>.</param>
/// <param name="CreatedBy">How the context was created: <c>factory</c>, <c>options</c> or <c>parameterless</c>.</param>
/// <param name="DefaultSchema">The model's default schema (<c>HasDefaultSchema</c>); null = the connection's schema.</param>
/// <param name="Culture">
/// The UI culture the enum display names were resolved in (<c>de-DE</c>); null if unknown. A model file (WP-64) keeps it:
/// the recipient sees the exporter's language.
/// </param>
public sealed record ModelExport(
    int FormatVersion,
    string EfVersion,
    string ContextType,
    string CreatedBy,
    string? DefaultSchema,
    IReadOnlyList<EntityExport> Entities,
    string? Culture = null)
{
    /// <summary>2: column facets of properties (3.10) – a cached model of version 1 is read again from the project.</summary>
    // 3: without ClrTypeFull (review 3.44.0, B6); 4: Culture (WP-64); 5: other columns, split tables, set type, NeededByEf, SkipNavigations, RequiredMembers, nested enums (deep review 3.84.0);
    // 6: IsAbstract, nested converters, ConverterNeedsInstance, IsView of a split table
    public const int CurrentFormatVersion = 6;
}

/// <param name="Name">Entity name as EF knows it (for shared-type entities not the CLR name).</param>
/// <param name="ClrType">
/// Full CLR type name, e.g. <c>Shop.Entities.Kunde</c>; <c>Shop.Entry`1</c> for a generic one. The entity's name for a join entity
/// without a class (<c>ArtikelTag</c>, in C# a <c>Dictionary&lt;string, object&gt;</c>).
/// </param>
/// <param name="Table">Mapped table; null if mapped to a view only or not at all (keyless query types).</param>
/// <param name="DbSet">Name of the context's <c>DbSet</c> property for the entity (<c>Kunden</c>); null without one (optional, added in 3.0).</param>
/// <param name="OtherColumns">Columns of its table that EF maps without a property of the entity itself; null for none (optional).</param>
/// <param name="SplitTables">Further tables or views of an entity split over several; null for none (optional).</param>
/// <param name="SetType">
/// The type in <c>db.Set&lt;…&gt;()</c> as C# writes it, where <paramref name="ClrType"/> does not say it (<c>Entry&lt;int&gt;</c>,
/// <c>Dictionary&lt;string, object&gt;</c>); null otherwise (optional).
/// </param>
/// <param name="IsSharedType">Several entities may have the type: <c>db.Set&lt;…&gt;("Name")</c> asks for this one by its name (optional).</param>
/// <param name="SkipNavigations">Its many-to-many navigations (<c>artikel.Tags</c>); null in a model file from before 3.85.</param>
/// <param name="RequiredMembers">
/// Properties and navigations with the C# keyword <c>required</c>: an object without one does not compile (CS9035). Null if there are none
/// or an older export does not say.
/// </param>
/// <param name="IsAbstract">The class is abstract: its rows are objects of a derived one (optional; false in an older export, too).</param>
public sealed record EntityExport(
    string Name,
    string ClrType,
    bool IsOwned,
    string? BaseType,
    string? Table,
    string? Schema,
    string? View,
    string? ViewSchema,
    IReadOnlyList<PropertyExport> Properties,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<ForeignKeyExport> ForeignKeys,
    string? DbSet = null,
    IReadOnlyList<OtherColumnExport>? OtherColumns = null,
    IReadOnlyList<SplitTableExport>? SplitTables = null,
    string? SetType = null,
    bool IsSharedType = false,
    IReadOnlyList<SkipNavigationExport>? SkipNavigations = null,
    IReadOnlyList<string>? RequiredMembers = null,
    bool IsAbstract = false);

/// <summary>A many-to-many navigation: it leads past the join table, whose entity has the foreign keys.</summary>
/// <param name="JoinEntity">The entity of the join table; null if EF names none.</param>
public sealed record SkipNavigationExport(string Name, string TargetEntity, string? JoinEntity);

/// <param name="Path">What it holds: a property of a complex type (<c>Adresse.Strasse</c>), the navigation to an owned type stored as JSON.</param>
/// <param name="Column">Column in the entity's table, as <see cref="PropertyExport.Column"/>.</param>
/// <param name="ViewColumn">Column in the entity's view, if it is mapped to one.</param>
public sealed record OtherColumnExport(string Path, string? Column, string? ViewColumn = null);

/// <param name="Table">A table or view.</param>
/// <param name="Schema">Null for the model's default schema.</param>
/// <param name="IsView">It is a view (<c>SplitToView</c>; optional, an older export says false for one, too).</param>
public sealed record SplitTableExport(string Table, string? Schema, bool IsView = false);

/// <param name="IsShadow">There is no C# property: a shadow property, one mapped to a field only, one of an indexer.</param>
/// <param name="ClrType">C# type as written outside its class, without nullability: <c>int</c>, <c>string</c>, <c>AuftragStatus</c>, <c>Kunde.Art</c>.</param>
/// <param name="Column">Column in the entity's table (in its view if it has no table).</param>
/// <param name="Converter">Value converter type, e.g. <c>JaNeinConverter</c>, <c>Kunde.JaNein</c> inside a class; null without one.</param>
/// <param name="ProviderClrType">Type the converter stores, e.g. <c>string</c>.</param>
/// <param name="Values">For enums and converted bools: every C# value with its database value.</param>
/// <param name="ViewColumn">Column in the entity's view, if it is mapped to one (queries use the view, SaveChanges the table).</param>
/// <param name="MaxLength">
/// Configured maximum length (<c>HasMaxLength</c>, <c>[MaxLength]</c>, a length in <c>HasColumnType</c>); null if not
/// configured – the provider's default store type says nothing about the project's intent.
/// </param>
/// <param name="Precision">Configured precision (<c>HasPrecision</c>, <c>[Precision]</c>, <c>HasColumnType("NUMBER(12,2)")</c>).</param>
/// <param name="Scale">Configured scale, as <paramref name="Precision"/>.</param>
/// <param name="ColumnNullable">
/// Whether EF treats <see cref="Column"/> as nullable – unlike <see cref="Nullable"/> this includes table sharing
/// (properties of derived types in a TPH table, optional owned types). Null if unknown.
/// </param>
/// <param name="NeededByEf">
/// EF Core itself reads the column whatever the code does: a concurrency token, a discriminator, or named in a query filter
/// (<c>HasQueryFilter</c>). Null = no, or not known (a model file from before 3.85).
/// </param>
/// <param name="ConverterNeedsInstance">
/// <c>HasConversion&lt;T&gt;()</c> cannot create the converter: it has no parameterless constructor (<c>new BoolToStringConverter("N", "J")</c>) or
/// cannot be named outside its class (private, protected) (optional; an older export says false for one, too).
/// </param>
public sealed record PropertyExport(
    string Name,
    string ClrType,
    bool Nullable,
    bool IsShadow,
    string? Column,
    string? ColumnType,
    string? Converter,
    string? ProviderClrType,
    bool IsFlagsEnum,
    IReadOnlyList<ValueMapping>? Values,
    string? ViewColumn = null,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null,
    bool? ColumnNullable = null,
    bool? NeededByEf = null,
    bool ConverterNeedsInstance = false);

/// <param name="Name">Enum member (<c>Offen</c>) or <c>true</c>/<c>false</c>.</param>
/// <param name="ClrValue">The C# value, invariant: the enum's number, <c>True</c>/<c>False</c>.</param>
/// <param name="ProviderValue">What is stored in the database, invariant text (<c>OFFEN</c>, <c>J</c>, <c>2</c>); null for NULL.</param>
/// <param name="DisplayName">
/// The member's <c>[Display(Name = …)]</c>, resolved through its <c>ResourceType</c> in the host's UI culture; null without
/// one (or if it could not be resolved).
/// </param>
public sealed record ValueMapping(string Name, string ClrValue, string? ProviderValue, string? DisplayName = null);

/// <param name="Properties">The dependent's FK properties.</param>
/// <param name="Navigation">Navigation on the dependent (<c>Auftrag.Kunde</c>); null without one.</param>
/// <param name="InverseNavigation">Navigation on the principal (<c>Kunde.Auftraege</c>); null without one.</param>
public sealed record ForeignKeyExport(
    IReadOnlyList<string> Properties,
    string PrincipalEntity,
    IReadOnlyList<string> PrincipalProperties,
    string? Navigation,
    string? InverseNavigation,
    bool IsUnique);
