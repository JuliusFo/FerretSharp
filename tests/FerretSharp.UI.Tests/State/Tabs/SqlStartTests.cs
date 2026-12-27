using FerretSharp.Core.Query;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class SqlStartTests
{
    /// <summary>Oracle does not tell <c>:von</c> from <c>:VON</c>: the type found for one is the other's (random breaks of R34). A type chosen stays.</summary>
    [Fact]
    public void A_type_found_goes_to_the_variable_whatever_its_case_and_only_to_a_text()
    {
        SqlVariable[] variables = [new("VON", SqlVariableType.Text, "1"), new("bis", SqlVariableType.Date, "")];

        Assert.Equal([new("VON", SqlVariableType.Number, "1"), variables[1]], SqlStart.WithType(variables, "von", new("von", SqlVariableType.Number, "")));
        Assert.Equal(variables, SqlStart.WithType(variables, "BIS", new("bis", SqlVariableType.Number, "")));
        Assert.Equal(variables, SqlStart.WithType(variables, "von", null));
    }
}
