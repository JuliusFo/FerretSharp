using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The dialog of an agent's proposal (WP-99 M3) shows the agent's values for what they are and takes no click on "Accept" in
/// its first moment (review of WP-99 M3).
/// </summary>
public sealed class AgentProposalDialogTests : ComponentTest
{
    [Fact]
    public async Task Accept_waits_a_moment_and_null_differs_from_the_text_null()
    {
        var proposal = new AgentProposal(Guid.NewGuid(), TestApp.Kunden.Ref, ["ID"],
            [new AgentProposedRow(AgentChangeKind.Update, ["7"], [new AgentProposedValue("NAME", null), new AgentProposedValue("ORT", "NULL")])], null);
        var accepted = 0;
        var dialog = Render<AgentProposalDialog>(p => p
            .Add(d => d.View, new AgentProposalView(proposal, "erp-test", Guid.NewGuid(), "Workspace 1"))
            .Add(d => d.Time, App.Time)
            .Add(d => d.OnAccept, () => accepted++));
        var accept = () => dialog.Find("button.primary");

        Assert.True(accept().HasAttribute("disabled"));
        Assert.Equal("NULL", dialog.Find(".agent-proposal span.null").TextContent);
        Assert.Equal("NULL", dialog.Find(".agent-proposal span.agent-value").TextContent); // the text NULL, not italic

        App.Time.Advance(AgentProposalDialog.AcceptDelay);

        await dialog.WaitForAssertionAsync(() => Assert.False(accept().HasAttribute("disabled")));
        await accept().ClickAsync(new MouseEventArgs()); // not Click(): under Linux the handler ran after the assert (CI)
        Assert.Equal(1, accepted);
    }

    /// <summary>Deep review 3.84.0 outside input, OA7: "1, MANDANT = 2" in a key read like a second column, two blanks like one.</summary>
    [Fact]
    public void Each_key_column_stands_for_itself_and_the_deletes_are_counted()
    {
        var proposal = new AgentProposal(Guid.NewGuid(), TestApp.Kunden.Ref, ["ID", "MANDANT"],
            [new AgentProposedRow(AgentChangeKind.Update, ["6", "2"], [new AgentProposedValue("NAME", "x")]),
             new AgentProposedRow(AgentChangeKind.Delete, ["1, MANDANT  = 2", "3"], []),
             new AgentProposedRow(AgentChangeKind.Update, ["7", "2"], [new AgentProposedValue("NAME", "x")])], null);

        var dialog = Render<AgentProposalDialog>(p => p
            .Add(d => d.View, new AgentProposalView(proposal, "erp-test", Guid.NewGuid(), "Workspace 1"))
            .Add(d => d.Time, App.Time));

        Assert.Equal(["1, MANDANT  = 2", "3"], dialog.FindAll(".proposal-delete .agent-key").Select(v => v.TextContent));
        Assert.Equal($"{ShellText.AgentProposal_Delete}: 1 · {ShellText.AgentProposal_Update}: 2", dialog.Find(".agent-counts").TextContent);
    }

    /// <summary>Code review R23, 11: 'A ' and 'A' looked the same, a no-break space like a blank.</summary>
    [Fact]
    public void Blanks_at_the_edge_and_other_spaces_are_drawn()
    {
        var proposal = new AgentProposal(Guid.NewGuid(), TestApp.Kunden.Ref, ["ID"],
            [new AgentProposedRow(AgentChangeKind.Update, ["A "], [new AgentProposedValue("NAME", " B\u00A0C\nD")])], null);

        var dialog = Render<AgentProposalDialog>(p => p
            .Add(d => d.View, new AgentProposalView(proposal, "erp-test", Guid.NewGuid(), "Workspace 1"))
            .Add(d => d.Time, App.Time));

        Assert.Equal(("A␣", "␣B[U+00A0]C↵D"), (dialog.Find(".agent-key").TextContent, dialog.Find(".agent-value").TextContent));
    }
}
