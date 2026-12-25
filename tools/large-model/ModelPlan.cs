using System.Text.RegularExpressions;

namespace FerretSharp.LargeModel;

/// <param name="Type">C# type without <c>?</c>.</param>
/// <param name="Column">Oracle type of the column.</param>
/// <param name="Configuration">Calls after <c>builder.Property(…)</c>; null = nothing to configure.</param>
/// <param name="Value">SQL expression for row <c>n</c> of the sample rows.</param>
/// <param name="InDatabase">False: a deliberate gap, the property has no column.</param>
internal sealed record PropertyPlan(string Name, string Type, bool Required, string Column, string? Configuration, string Value, bool InDatabase = true);

/// <param name="HasConstraint">False: only the model knows the relationship, as often in schemas maintained by hand.</param>
/// <param name="Collection">The navigation on the other side; null = none.</param>
internal sealed record ReferencePlan(EntityPlan Target, bool HasConstraint, string? Collection)
{
    public string Property => Target.Name + "Id";
}

internal sealed class EntityPlan(string area, string name, bool isMasterData)
{
    public string Area { get; } = area;

    public string Name { get; } = name;

    public string Table { get; } = OracleName.Of(name);

    /// <summary>Derived from the sample's <c>Stammdaten</c>: id, name, active, created and changed come from there.</summary>
    public bool IsMasterData { get; } = isMasterData;

    public string Key => IsMasterData ? "Id" : Name + "Id";

    public List<PropertyPlan> Properties { get; } = [];

    public List<ReferencePlan> References { get; } = [];

    /// <summary>Navigations of other entities that end here: (their entity, name of the collection).</summary>
    public List<(EntityPlan Entity, string Name)> Collections { get; } = [];

    /// <summary>A column the model does not know (deliberate gap); null for most.</summary>
    public string? ExtraColumn { get; set; }

    public IEnumerable<string> AllProperties =>
        (IsMasterData ? ModelPlan.MasterData.Select(p => p.Name) : [])
        .Prepend(Key)
        .Concat(Properties.Select(p => p.Name))
        .Concat(References.Select(r => r.Property));
}

/// <summary>
/// Which entities, properties and relationships the large model has: 17 areas with 25 entities each, about 4,000 properties –
/// the size FerretSharp was measured against. No random numbers: the same call gives the same project.
/// </summary>
internal sealed class ModelPlan
{
    private const int MasterDataPerArea = 5;

    private static readonly string[] AreaNames =
    [
        "Einkauf", "Verkauf", "Lager", "Produktion", "Versand", "Finanz", "Personal", "Service", "Qualitaet", "Projekt",
        "Vertrag", "Marketing", "Technik", "Planung", "Logistik", "Kasse", "Archiv",
    ];

    private static readonly string[] Nouns =
    [
        // the first five are master data
        "Art", "Gruppe", "Stufe", "Region", "Quelle",
        "Beleg", "Position", "Vorgang", "Buchung", "Kontakt", "Termin", "Dokument", "Notiz", "Preis", "Bestand", "Meldung",
        "Freigabe", "Zuordnung", "Historie", "Regel", "Ausnahme", "Auswertung", "Paket", "Anlage", "Protokoll",
    ];

    public static int MaxEntities => AreaNames.Length * Nouns.Length;

    /// <summary>The columns of the sample's base class besides the key (samples, Stammdaten.cs).</summary>
    public static IReadOnlyList<PropertyPlan> MasterData { get; } =
    [
        new("Bezeichnung", "string", true, "VARCHAR2(100 CHAR)", null, "'Eintrag ' || n"),
        new("Aktiv", "bool", true, "NUMBER(1)", null, "CASE WHEN MOD(n, 10) = 0 THEN 0 ELSE 1 END"),
        new("ErstelltAm", "DateTime", false, "DATE", null, "SYSDATE - n"),
        new("GeaendertAm", "DateTime", false, "TIMESTAMP(6)", null, "NULL"),
    ];

    public IReadOnlyList<EntityPlan> Entities { get; private init; } = [];

    public IEnumerable<string> Areas => Entities.Select(e => e.Area).Distinct();

    public static ModelPlan Create(int count)
    {
        var entities = new List<EntityPlan>();
        for (var i = 0; i < count; i++)
        {
            var area = AreaNames[i / Nouns.Length];
            var noun = i % Nouns.Length;
            var entity = new EntityPlan(area, area + Nouns[noun], noun < MasterDataPerArea);
            AddProperties(entity, i);
            if (!entity.IsMasterData)
            {
                AddReferences(entity, i, entities);
            }

            entities.Add(entity);
        }

        return new ModelPlan { Entities = entities };
    }

    private static void AddProperties(EntityPlan entity, int index)
    {
        if (entity.IsMasterData)
        {
            entity.Properties.Add(new PropertyPlan("Kuerzel", "string", false, "VARCHAR2(10 CHAR)", ".HasMaxLength(10)", "'K' || n"));
        }
        else
        {
            entity.Properties.Add(new PropertyPlan("Nummer", "string", true, "VARCHAR2(20 CHAR)", ".HasMaxLength(20).IsRequired()", "'N-' || n"));
            entity.Properties.Add(new PropertyPlan("ErstelltAm", "DateTime", true, "DATE", null, "SYSDATE - n"));
            entity.Properties.Add(new PropertyPlan("ErstelltVon", "string", false, "VARCHAR2(30 CHAR)", ".HasMaxLength(30)", "'USER' || MOD(n, 5)"));
            entity.Properties.Add(new PropertyPlan("GeaendertAm", "DateTime", false, "TIMESTAMP(6)", null, "NULL"));
            var pool = Pool(entity.Area);
            for (var p = 0; p < 3 + index % 2; p++)
            {
                entity.Properties.Add(pool[(index + p) % pool.Length]);
            }
        }

        // Deliberate gaps, so that the report has something to show at this size too. A query for whole rows of an entity with
        // "Zusatz" ends in ORA-00904, as with Kunde.Email in the small sample.
        if (index % 50 == 30)
        {
            entity.Properties.Add(new PropertyPlan("Zusatz", "string", false, "VARCHAR2(50 CHAR)", ".HasMaxLength(50)", "NULL", InDatabase: false));
        }

        if (index % 60 == 40)
        {
            entity.ExtraColumn = "ALTKENNZEICHEN";
        }
    }

    private static PropertyPlan[] Pool(string area) =>
    [
        new("Status", area + "Status", true, "VARCHAR2(20 CHAR)", $".HasConversion(new UpperCaseEnumConverter<{area}Status>()).HasMaxLength(20)",
            "CASE MOD(n, 3) WHEN 0 THEN 'NEU' WHEN 1 THEN 'AKTIV' ELSE 'ERLEDIGT' END"),
        new("Betrag", "decimal", false, "NUMBER(12,2)", ".HasPrecision(12, 2)", "n * 12.5"),
        new("Gesperrt", "bool", true, "CHAR(1 BYTE)", ".HasConversion(new JaNeinConverter()).HasColumnType(\"CHAR(1)\")", "CASE WHEN MOD(n, 7) = 0 THEN 'J' ELSE 'N' END"),
        new("Bemerkung", "string", false, "VARCHAR2(2000 CHAR)", ".HasMaxLength(2000)", "'Bemerkung ' || n"),
        new("Prioritaet", area + "Prioritaet", true, "NUMBER(2)", null, "MOD(n, 3) + 1"),
        new("Menge", "decimal", false, "NUMBER(10,3)", ".HasPrecision(10, 3)", "n / 4"),
        new("GueltigBis", "DateTime", false, "DATE", null, "SYSDATE + n"),
    ];

    /// <summary>One master data table of the area and one earlier entity, every fifth time of another area. Every third without constraint.</summary>
    private static void AddReferences(EntityPlan entity, int index, List<EntityPlan> earlier)
    {
        var masterData = earlier.Where(e => e.IsMasterData && e.Area == entity.Area).ToList();
        Add(masterData[index % masterData.Count], index % 3 != 0, collection: false);

        var sameArea = index % 5 != 0;
        var others = earlier.Where(e => !e.IsMasterData && e.Area == entity.Area == sameArea).ToList();
        if (others.Count > 0)
        {
            Add(others[index * 7 % others.Count], index % 3 != 1, collection: index % 2 == 0);
        }

        void Add(EntityPlan target, bool hasConstraint, bool collection)
        {
            var name = collection ? entity.Name + "Liste" : null;
            entity.References.Add(new ReferencePlan(target, hasConstraint, name));
            if (name is not null)
            {
                target.Collections.Add((entity, name));
            }
        }
    }
}

/// <summary>The naming convention of the sample (OracleNamingConvention), for the schema script.</summary>
internal static partial class OracleName
{
    public static string Of(string name) => WordBoundary().Replace(name, "_$1").ToUpperInvariant();

    [GeneratedRegex("(?<=[a-z0-9])([A-Z])")]
    private static partial Regex WordBoundary();
}
