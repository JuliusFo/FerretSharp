using Bunit;
using FerretSharp.UI.Components.Sql;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>
/// The read-only SQL viewer (small-ddl-search) keeps its editor and replaces the text ("Without owner"; an open search stays
/// open) – also a text that came while the editor was being created, which was created with the first one (review of the
/// branch: broken, the view would quietly keep showing the old DDL).
/// </summary>
public sealed class SqlViewerTests : ComponentTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_text_replaces_the_one_of_the_editor(bool whileCreating)
    {
        var monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        var create = monaco.SetupVoid("create", _ => true);
        if (!whileCreating)
        {
            create.SetVoidResult();
        }

        var viewer = Render<SqlViewer>(p => p.Add(v => v.Sql, "CREATE TABLE \"APP_USER\".\"KUNDEN\""));
        viewer.Render(p => p.Add(v => v.Sql, "CREATE TABLE \"KUNDEN\""));
        if (whileCreating)
        {
            Assert.DoesNotContain(monaco.Invocations, i => i.Identifier == "replaceText");
            create.SetVoidResult();
        }

        viewer.WaitForAssertion(() =>
        {
            var replaced = Assert.Single(monaco.Invocations, i => i.Identifier == "replaceText");
            Assert.Equal("CREATE TABLE \"KUNDEN\"", replaced.Arguments[1]);
        }, TimeSpan.FromSeconds(5));
        Assert.Equal("CREATE TABLE \"APP_USER\".\"KUNDEN\"", Assert.Single(monaco.Invocations, i => i.Identifier == "create").Arguments[2]);
    }
}
