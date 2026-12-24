using System.Runtime.InteropServices;
using FerretSharp.Core.AppTrace;

namespace FerretSharp.Core.Tests.AppTrace;

/// <summary>WP-45: the bytes of the DiagnosticSource bridge's events, as the runtime writes them.</summary>
public sealed class BridgePayloadTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static byte[] Bytes(string text) => MemoryMarshal.AsBytes(text.AsSpan()).ToArray();

    [Fact]
    public void An_event_is_read_with_its_fields_and_its_stack()
    {
        var stack = new CallStack();
        var data = Bytes($"{EfEvents.Listener}\0{EfEvents.CommandExecuting}\0\u0002Context\0c:0\0CommandId\0\0");

        var read = BridgePayload.Read(data, At, name => name == EfEvents.CommandExecuting ? stack : null);

        Assert.NotNull(read);
        Assert.Equal((EfEvents.CommandExecuting, At, "c:0", null), (read.Name, read.Time, read.Field(EfEvents.Context), read.Field(EfEvents.CommandId)));
        Assert.Equal(2, read.Fields.Count);
        Assert.Same(stack, read.Stack);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"dotnet\" exec Shop.dll\0")] // the bridge's own messages
    [InlineData("HttpHandlerDiagnosticListener\0Microsoft.EntityFrameworkCore.X\0\0")]
    [InlineData("Microsoft.EntityFrameworkCore\0")]
    [InlineData("Microsoft.EntityFrameworkCore\0Cut")]
    public void Anything_else_is_skipped(string data) => Assert.Null(BridgePayload.Read(Bytes(data), At));

    [Fact]
    public void Fields_cut_short_are_left_out()
    {
        var read = BridgePayload.Read(Bytes($"{EfEvents.Listener}\0{EfEvents.CommandExecuted}\0\u0005Text\0SELECT 1\0Sou"), At);

        Assert.Equal(["Text"], read!.Fields.Keys);
    }
}
