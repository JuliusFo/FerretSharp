using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using FerretSharp.Core.Data;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// The reader every query of a session hands on (WP-86): counts the rows read for the measure of the action
/// (<see cref="DbMeasure"/>) and passes everything else to ODP.NET's reader unchanged. Oracle-specific getters go to
/// <see cref="Oracle"/> (<see cref="OracleReading.Oracle"/>); the rows are read here.
/// </summary>
internal sealed class CountingReader : DbDataReader, IDbColumnSchemaGenerator
{
    private readonly long _rowSize;
    private readonly long _firstFetchSize;
    private long _rows;
    private bool _counted;

    public CountingReader(OracleDataReader oracle)
    {
        Oracle = oracle;
        _rowSize = oracle.RowSize;
        _firstFetchSize = oracle.FetchSize;
    }

    public OracleDataReader Oracle { get; }

    /// <summary>Hands the rows read and the further fetches they took to the measure, once; before the reader closes.</summary>
    public void Count()
    {
        if (_counted || DbMeasure.Current is null)
        {
            return;
        }

        _counted = true;
        long fetchSize;
        bool longColumn;
        try
        {
            fetchSize = Oracle.FetchSize;
            longColumn = HasLongColumn();
        }
        catch (InvalidOperationException)
        {
            fetchSize = _firstFetchSize; // closed already (ORA-50045)
            longColumn = false;
        }

        DbMeasure.CountFetched(_rows, RoundTripEstimate.Of(_rows, _rowSize, _firstFetchSize, fetchSize, longColumn) - 1);
    }

    /// <summary>A LONG or LONG RAW column in the row: then the execute brings no rows (<see cref="RoundTripEstimate"/>).</summary>
    private bool HasLongColumn()
    {
        for (var i = 0; i < Oracle.FieldCount; i++)
        {
            if (Oracle.GetDataTypeName(i).StartsWith("Long", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public override bool Read()
    {
        if (!Oracle.Read())
        {
            return false;
        }

        _rows++;
        return true;
    }

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (!await Oracle.ReadAsync(cancellationToken))
        {
            return false;
        }

        _rows++;
        return true;
    }

    public override int Depth => Oracle.Depth;

    public override int FieldCount => Oracle.FieldCount;

    public override int VisibleFieldCount => Oracle.VisibleFieldCount;

    public override bool HasRows => Oracle.HasRows;

    public override bool IsClosed => Oracle.IsClosed;

    public override int RecordsAffected => Oracle.RecordsAffected;

    public override object this[int ordinal] => Oracle[ordinal];

    public override object this[string name] => Oracle[name];

    public override bool GetBoolean(int ordinal) => Oracle.GetBoolean(ordinal);

    public override byte GetByte(int ordinal) => Oracle.GetByte(ordinal);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
        Oracle.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);

    public override char GetChar(int ordinal) => Oracle.GetChar(ordinal);

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
        Oracle.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);

    public override string GetDataTypeName(int ordinal) => Oracle.GetDataTypeName(ordinal);

    public override DateTime GetDateTime(int ordinal) => Oracle.GetDateTime(ordinal);

    public override decimal GetDecimal(int ordinal) => Oracle.GetDecimal(ordinal);

    public override double GetDouble(int ordinal) => Oracle.GetDouble(ordinal);

    public override Type GetFieldType(int ordinal) => Oracle.GetFieldType(ordinal);

    public override float GetFloat(int ordinal) => Oracle.GetFloat(ordinal);

    public override Guid GetGuid(int ordinal) => Oracle.GetGuid(ordinal);

    public override short GetInt16(int ordinal) => Oracle.GetInt16(ordinal);

    public override int GetInt32(int ordinal) => Oracle.GetInt32(ordinal);

    public override long GetInt64(int ordinal) => Oracle.GetInt64(ordinal);

    public override string GetName(int ordinal) => Oracle.GetName(ordinal);

    public override int GetOrdinal(string name) => Oracle.GetOrdinal(name);

    public override string GetString(int ordinal) => Oracle.GetString(ordinal);

    public override object GetValue(int ordinal) => Oracle.GetValue(ordinal);

    public override int GetValues(object[] values) => Oracle.GetValues(values);

    public override bool IsDBNull(int ordinal) => Oracle.IsDBNull(ordinal);

    public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => Oracle.IsDBNullAsync(ordinal, cancellationToken);

    public override T GetFieldValue<T>(int ordinal) => Oracle.GetFieldValue<T>(ordinal);

    public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) =>
        Oracle.GetFieldValueAsync<T>(ordinal, cancellationToken);

    public override Stream GetStream(int ordinal) => Oracle.GetStream(ordinal);

    public override TextReader GetTextReader(int ordinal) => Oracle.GetTextReader(ordinal);

    public override Type GetProviderSpecificFieldType(int ordinal) => Oracle.GetProviderSpecificFieldType(ordinal);

    public override object GetProviderSpecificValue(int ordinal) => Oracle.GetProviderSpecificValue(ordinal);

    public override int GetProviderSpecificValues(object[] values) => Oracle.GetProviderSpecificValues(values);

    public override DataTable? GetSchemaTable() => Oracle.GetSchemaTable();

    public override Task<DataTable?> GetSchemaTableAsync(CancellationToken cancellationToken = default) => Oracle.GetSchemaTableAsync(cancellationToken);

    public override Task<ReadOnlyCollection<DbColumn>> GetColumnSchemaAsync(CancellationToken cancellationToken = default) =>
        Oracle.GetColumnSchemaAsync(cancellationToken);

    public ReadOnlyCollection<DbColumn> GetColumnSchema() => Oracle.GetColumnSchema();

    public override bool NextResult() => Oracle.NextResult();

    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => Oracle.NextResultAsync(cancellationToken);

    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    public override void Close() => Oracle.Close();

    public override Task CloseAsync() => Oracle.CloseAsync();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Oracle.Dispose();
        }

        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => Oracle.DisposeAsync();
}
