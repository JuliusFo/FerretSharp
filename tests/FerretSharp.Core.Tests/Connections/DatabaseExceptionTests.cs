using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>
/// R11 A17 (decision of the user): on Prod, log and SQL history keep only the Oracle error codes – Oracle 23 writes column values
/// into the message of a plain DML error. The error dialog keeps the whole message.
/// </summary>
public sealed class DatabaseExceptionTests
{
    private static readonly DatabaseException Duplicate = new(
        "ORA-00001: unique constraint (APP.PK_KUNDEN) violated on table APP.KUNDEN columns (NAME)\nORA-03301: (ORA-00001 details) row with column values (NAME:'Müller')",
        "ORA-00001");

    [Fact]
    public void On_prod_only_the_codes_are_logged()
    {
        Assert.Equal("ORA-00001, ORA-03301", Duplicate.LogText(codesOnly: true));
        Assert.Equal(Duplicate.Display, Duplicate.LogText(codesOnly: false));
        Assert.Contains("Müller", Duplicate.Display);
    }

    [Fact]
    public void A_message_of_ferretsharps_own_stays_as_it_is()
    {
        var own = new DatabaseException("Changes are being written.");

        Assert.Equal("Changes are being written.", own.LogText(codesOnly: true));
    }
}
