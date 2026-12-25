using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class ConnectionFormTests
{
    /// <summary>As SQL*Plus takes it, the password would stand in connections.json.</summary>
    [Theory]
    [InlineData("app_a/geheim", false)]
    [InlineData("app_a@db01", false)]
    [InlineData("\"app@a\"", true)]
    [InlineData("/", true)] // the login of the operating system
    public void A_user_with_a_password_is_refused(string user, bool allowed)
    {
        var form = ConnectionForm.FromProfile(TestApp.Profile("ERP"), ConnectionEnvironments.Default);
        form.User = user;

        Assert.Equal(allowed, !form.ToProfile().Errors.ContainsKey(ConnectionField.User));
    }
}
