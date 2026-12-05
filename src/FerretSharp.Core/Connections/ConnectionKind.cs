using System.Text.Json;
using System.Text.Json.Serialization;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The environment a connection belongs to, by its id (WP-103): one of the four built in (<see cref="Dev"/>, <see cref="Test"/>,
/// <see cref="Prod"/>, <see cref="Other"/>) or one the user defined (<see cref="ConnectionEnvironment"/>). What it is called, its
/// color and whether it is production come from <see cref="ConnectionEnvironments"/>, never from the id itself – except for the
/// built-in ones, whose production flag is fixed (decision of the user, 2026-12-05).
/// </summary>
/// <remarks>
/// Until WP-103 an enum; the JSON stays the same (<c>"dev"</c>, <c>"test"</c>, <c>"prod"</c>, <c>"other"</c>), so a
/// <c>connections.json</c> of an older version reads unchanged. <c>default</c> is <see cref="Dev"/>, as the enum's was.
/// </remarks>
[JsonConverter(typeof(ConnectionKindJsonConverter))]
public readonly struct ConnectionKind : IEquatable<ConnectionKind>
{
    private const string DevId = "dev";
    private const string TestId = "test";
    private const string ProdId = "prod";
    private const string OtherId = "other";

    private readonly string? _id;

    private ConnectionKind(string id) => _id = id;

    public static ConnectionKind Dev { get; } = new(DevId);

    public static ConnectionKind Test { get; } = new(TestId);

    public static ConnectionKind Prod { get; } = new(ProdId);

    public static ConnectionKind Other { get; } = new(OtherId);

    /// <summary>The four built-in environments, in their default order.</summary>
    public static IReadOnlyList<ConnectionKind> BuiltIn { get; } = [Dev, Test, Prod, Other];

    /// <summary>The id as it is saved: lower-case for the built-in ones, as given for one the user defined.</summary>
    public string Id => _id ?? DevId;

    public bool IsBuiltIn => Id is DevId or TestId or ProdId or OtherId;

    /// <summary>
    /// The production flag that holds without the list of environments: fixed for the built-in ones, and <c>true</c> for any
    /// other – an environment nobody resolved never loses its protection (<see cref="ConnectionProfile.IsProduction"/>).
    /// </summary>
    public bool ProductionUnresolved => !IsBuiltIn || Id == ProdId;

    /// <summary>The kind with this id; the built-in ones in any case (<c>"Prod"</c>, as the enum read it), others as given.</summary>
    /// <exception cref="ArgumentException">The id is empty.</exception>
    public static ConnectionKind FromId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("An environment needs an id.", nameof(id));
        }

        var trimmed = id.Trim();
        return BuiltIn.FirstOrDefault(k => string.Equals(k.Id, trimmed, StringComparison.OrdinalIgnoreCase)) is { _id: not null } builtIn
            ? builtIn
            : new ConnectionKind(trimmed);
    }

    /// <summary>A new id for an environment the user defines.</summary>
    public static ConnectionKind NewCustom() => new("env-" + Guid.NewGuid().ToString("N")[..12]);

    public bool Equals(ConnectionKind other) => string.Equals(Id, other.Id, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ConnectionKind other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);

    public static bool operator ==(ConnectionKind left, ConnectionKind right) => left.Equals(right);

    public static bool operator !=(ConnectionKind left, ConnectionKind right) => !left.Equals(right);

    public override string ToString() => Id;
}

/// <summary>Writes the id as text; reads text (any case for the built-in ids) and, from hand-edited files, the old enum numbers.</summary>
internal sealed class ConnectionKindJsonConverter : JsonConverter<ConnectionKind>
{
    public override ConnectionKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && number >= 0 && number < ConnectionKind.BuiltIn.Count)
        {
            return ConnectionKind.BuiltIn[number];
        }

        if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { } id || string.IsNullOrWhiteSpace(id))
        {
            throw new JsonException("An environment is given by its id as text.");
        }

        return ConnectionKind.FromId(id);
    }

    public override void Write(Utf8JsonWriter writer, ConnectionKind value, JsonSerializerOptions options) => writer.WriteStringValue(value.Id);

    public override ConnectionKind ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ConnectionKind.FromId(reader.GetString() ?? "");

    public override void WriteAsPropertyName(Utf8JsonWriter writer, ConnectionKind value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.Id);
}
