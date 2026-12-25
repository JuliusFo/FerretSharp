using Bunit;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Connections;

public sealed class PasswordDialogTests : ComponentTest
{
    /// <summary>
    /// Deep review 3.84.0 outside-input, OI5: user and address were one text – a quoted user with an @ read as another target, right
    /// where the password is typed.
    /// </summary>
    [Fact]
    public void User_and_address_are_shown_apart()
    {
        var profile = TestApp.Profile("ERP") with { User = "\"APP@db99:1521/ORCL\"" };

        var dialog = Render<PasswordDialog>(p => p
            .AddCascadingValue(App.Shell).Add(d => d.Request, new PasswordRequest(profile, ShowWhenConnected: false)).Add(d => d.Lifecycle, App.Lifecycle));

        Assert.Equal([profile.User, profile.Address.Display], dialog.FindAll("p code bdi").Select(e => e.TextContent));
    }
}
