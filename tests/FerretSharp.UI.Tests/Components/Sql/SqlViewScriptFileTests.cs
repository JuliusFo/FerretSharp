using Bunit;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Scripts;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>
/// Review 3.83.0, C1: a tab linked to a script file (WP-77) whose file changes on disk – a <c>git pull</c>. What the tab does then
/// is decided in the view; a condition gone, the user's text or a colleague's version would be replaced without a word.
/// </summary>
public sealed class SqlViewScriptFileTests : ComponentTest
{
    private const string Path = "a.sql";
    private const string Original = "SELECT 1 FROM dual";
    private const string Pulled = "SELECT 2 FROM dual";

    private readonly TestFolder _folder = new();
    private readonly ScriptLibrary _library;

    /// <summary>The editor's module as <see cref="OpenAsync"/> gave it to the view.</summary>
    private BunitJSModuleInterop? _monaco;

    public SqlViewScriptFileTests()
    {
        Directory.CreateDirectory(_folder.Combine("scripts"));
        _library = new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false);
        Services.AddSingleton(_library);
        Services.AddSingleton(Substitute.For<IFileReveal>());
        Services.AddSingleton(App.History);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _library.Dispose();
            _folder.Dispose();
        }
    }

    private string File => _folder.Combine("scripts", Path);

    /// <summary>The tab as opened from the file; <paramref name="typed"/> is what the editor holds by now.</summary>
    private async Task<(SqlTab Tab, IRenderedComponent<SqlView> View)> OpenAsync(string typed)
    {
        await System.IO.File.WriteAllTextAsync(File, Original, Ct);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        await _library.RefreshAsync();
        var root = _library.RootsFor(scope.Active.Profile)[0];
        var tab = App.Shell.OpenScriptIn(App.WorkspaceOf(scope).WorkspaceId, root, Path, await ScriptFiles.ReadAsync(root.Path, Path, Ct))!;
        tab.Text = typed;
        _monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        _monaco.Setup<string?>("getText", _ => true).SetResult(typed);
        var view = Render<SqlView>(p => p
            .Add(v => v.Tab, tab)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle));
        return (tab, view);
    }

    private async Task PullAsync()
    {
        await OverwriteAsync("\n"); // another length: the stamp differs also within the clock's step
        await _library.RefreshAsync();
    }

    private async Task OverwriteAsync(string end = "")
    {
        // The view may still read it from opening: under load the write found the file in use (deep review 3.83.0 read path, C11).
        for (var tries = 0; ; tries++)
        {
            try
            {
                await System.IO.File.WriteAllTextAsync(File, Pulled + end, Ct);
                break;
            }
            catch (IOException) when (tries < 20)
            {
                await Task.Delay(50, Ct);
            }
        }
    }

    [Theory]
    [InlineData(Original, false)]
    [InlineData("SELECT 42 FROM dual", true)]
    public async Task A_file_changed_on_disk_is_taken_quietly_only_without_changes_of_the_tab_s_own(string typed, bool asks)
    {
        var (tab, view) = await OpenAsync(typed);

        await PullAsync();

        if (asks)
        {
            await view.WaitForAssertionAsync(() => Assert.Contains(TextFormat.Format(ScriptViewText.Notice_ChangedOnDisk, Path), view.Find(".script-notice").TextContent, StringComparison.Ordinal));
            Assert.Equal(typed, tab.Text);
        }
        else
        {
            await view.WaitForAssertionAsync(() => Assert.Equal(Pulled, tab.Text.TrimEnd()));
            Assert.False(tab.ScriptChanged);
            Assert.Empty(view.FindAll(".script-notice"));
        }
    }

    [Fact]
    public async Task Saving_over_a_file_changed_on_disk_asks_first()
    {
        const string typed = "SELECT 42 FROM dual";
        var (_, view) = await OpenAsync(typed);
        await OverwriteAsync(); // not noticed yet

        await view.Find("button[title^='" + TextFormat.Format(ScriptViewText.SqlView_SaveTitle, Path) + "']").ClickAsync(new MouseEventArgs());

        var question = view.FindComponent<ConfirmDialog>();
        Assert.Contains(TextFormat.Format(ScriptViewText.Confirm_ChangedText, Path), question.Markup, StringComparison.Ordinal);
        Assert.Equal(Pulled, await System.IO.File.ReadAllTextAsync(File, Ct));

        await view.InvokeAsync(() => question.Instance.OnConfirm.InvokeAsync());

        Assert.Equal(typed, (await System.IO.File.ReadAllTextAsync(File, Ct)).TrimEnd());
    }

    private Task ClickSaveAsync(IRenderedComponent<SqlView> view) =>
        FireAsync(view, "button[title^='" + TextFormat.Format(ScriptViewText.SqlView_SaveTitle, Path) + "']", b => b.ClickAsync(new MouseEventArgs()));

    /// <summary>
    /// Deep review 3.84.0 sql-tools, A1: restored while Monaco still loaded, the tab took the pulled file, but the editor was created with the text
    /// of before – and the next save put that over the pull.
    /// </summary>
    [Fact]
    public async Task A_pull_taken_before_the_editor_is_there_reaches_the_editor()
    {
        var monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        monaco.Mode = JSRuntimeMode.Loose;
        var create = monaco.SetupVoid("create", _ => true); // held
        await System.IO.File.WriteAllTextAsync(File, Original, Ct);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        await _library.RefreshAsync(Ct);
        var root = _library.RootsFor(scope.Active.Profile)[0];
        var tab = App.Shell.OpenScriptIn(App.WorkspaceOf(scope).WorkspaceId, root, Path, await ScriptFiles.ReadAsync(root.Path, Path, Ct))!;
        var view = Render<SqlView>(p => p.Add(v => v.Tab, tab).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));
        await Wait.UntilAsync(() => create.Invocations.Count > 0, "the editor is being created");

        await PullAsync();
        await view.WaitForAssertionAsync(() => Assert.Equal(Pulled, tab.Text.TrimEnd()));
        await view.InvokeAsync(() => create.SetVoidResult());

        await Wait.UntilAsync(() => view.InvokeAsync(() => monaco.Invocations["setText"].Any(i => ((string)i.Arguments[1]!).TrimEnd() == Pulled)), "the editor gets the text");
    }

    /// <summary>
    /// A2: "keep mine", then away and back with another branch – the bar went on saying the file is gone, and "Save" replaced the colleague's
    /// version without a question.
    /// </summary>
    [Fact]
    public async Task A_file_that_came_back_is_not_replaced_without_asking()
    {
        const string typed = "SELECT 42 FROM dual";
        var (_, view) = await OpenAsync(typed);
        await PullAsync();
        // Not any notice: a file held for a moment is said to be in use first, and asked for again 2 s later.
        await view.WaitForAssertionAsync(() => Assert.Contains(view.FindAll(".script-notice button"), b => b.TextContent.Trim() == ScriptViewText.Notice_Keep));
        await view.InvokeAsync(() => view.FindAll(".script-notice button").Single(b => b.TextContent.Trim() == ScriptViewText.Notice_Keep).ClickAsync(new MouseEventArgs()));
        System.IO.File.Delete(File);
        await _library.RefreshAsync(Ct);
        await view.WaitForAssertionAsync(() => Assert.Contains(TextFormat.Format(ScriptViewText.Notice_Missing, Path), view.Find(".script-notice").TextContent, StringComparison.Ordinal));

        await PullAsync();
        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindAll(".script-notice")));
        await ClickSaveAsync(view);

        await view.WaitForAssertionAsync(() => Assert.Single(view.FindComponents<ConfirmDialog>()));
        Assert.Equal(Pulled, (await System.IO.File.ReadAllTextAsync(File, Ct)).TrimEnd());
    }

    /// <summary>A2: said to be gone, but there by now: "Save creates it again" creates and never replaces.</summary>
    [Fact]
    public async Task Creating_a_missing_file_again_asks_if_it_is_there_after_all()
    {
        var (_, view) = await OpenAsync("SELECT 42 FROM dual");
        System.IO.File.Delete(File);
        await _library.RefreshAsync(Ct);
        await view.WaitForElementAsync(".script-notice");
        await OverwriteAsync(); // the list does not know yet

        await ClickSaveAsync(view);

        await view.WaitForAssertionAsync(() => Assert.Single(view.FindComponents<ConfirmDialog>()));
        Assert.Equal(Pulled, await System.IO.File.ReadAllTextAsync(File, Ct));
    }

    /// <summary>Code review of R31, 6: "Overwrite" and Ctrl+S one after the other – side by side the second met the file the first wrote, and asked again.</summary>
    [Fact]
    public async Task Saving_while_the_file_is_overwritten_waits_for_it()
    {
        const string typed = "SELECT 42 FROM dual";
        var (tab, view) = await OpenAsync(typed);
        await OverwriteAsync();
        await ClickSaveAsync(view);
        var text = _monaco!.Setup<string?>("getText", _ => true); // held

        var overwrite = view.InvokeAsync(() => view.FindComponent<ConfirmDialog>().Instance.OnConfirm.InvokeAsync());
        await ClickSaveAsync(view);
        Assert.Equal(Pulled, await System.IO.File.ReadAllTextAsync(File, Ct));
        text.SetResult(typed);
        await overwrite;

        Assert.Equal(typed, (await System.IO.File.ReadAllTextAsync(File, Ct)).TrimEnd());
        Assert.False(tab.ScriptChanged);
        Assert.Empty(view.FindComponents<ConfirmDialog>());
        Assert.Empty(view.FindAll(".script-notice"));
    }

    /// <summary>Code review of R31, 7: the changed file is in use only when it is read – tried again, or the tab kept the old text for good.</summary>
    [Fact]
    public async Task A_changed_file_in_use_while_it_is_read_is_read_later()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "File locks are advisory on Linux.");
        var (tab, view) = await OpenAsync(Original);
        var text = _monaco!.Setup<string?>("getText", _ => true); // held: between the hash and the read
        await PullAsync();
        await Wait.UntilAsync(() => text.Invocations.Count > 0, "the tab asks for its text");

        await using (new FileStream(File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            text.SetResult(Original);
            await view.WaitForAssertionAsync(() => Assert.NotEmpty(view.FindAll(".script-notice")));
            Assert.Equal(Original, tab.Text);
        }

        await Wait.UntilAsync(() => tab.Text.TrimEnd() == Pulled, "the file is read again");
        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindAll(".script-notice")));
    }

    /// <summary>Code review of R31, 8: the personal folder is made by the first save – gone, the bar said "folder missing" and saving asked about a change.</summary>
    /// <summary>Review 3.86.0, A4: an older check that ended last took the notice away, and "Save" asked whether to replace a file that is gone.</summary>
    [Fact]
    public async Task A_check_overtaken_by_a_newer_one_does_not_decide()
    {
        var (tab, view) = await OpenAsync(Original);
        var older = new TaskCompletionSource<string?>(); // its continuation runs on the view's thread, before what is invoked next
        var asked = 0;
        await view.InvokeAsync(() => view.Instance.ReadFileHash = (_, _, _) => asked++ == 0 ? older.Task : Task.FromResult<string?>(null));
        await OverwriteAsync("\n");
        await _library.RefreshAsync(Ct);
        await view.WaitForAssertionAsync(() => Assert.Equal(1, asked));
        System.IO.File.Delete(File);
        await _library.RefreshAsync(Ct);
        await view.WaitForAssertionAsync(() => Assert.Contains(TextFormat.Format(ScriptViewText.Notice_Missing, Path), view.Find(".script-notice").TextContent, StringComparison.Ordinal));

        await view.InvokeAsync(() => older.SetResult(tab.Script!.FileHash));
        await view.InvokeAsync(() => Task.CompletedTask);

        Assert.Contains(TextFormat.Format(ScriptViewText.Notice_Missing, Path), view.Find(".script-notice").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_makes_the_personal_folder_again()
    {
        var (_, view) = await OpenAsync(Original);
        Core.IO.SafeDelete.DirectoryBelow(_folder.Path, _folder.Combine("scripts"));
        await _library.RefreshAsync(Ct);
        await view.WaitForAssertionAsync(() => Assert.Contains(TextFormat.Format(ScriptViewText.Notice_Missing, Path), view.Find(".script-notice").TextContent, StringComparison.Ordinal));

        await ClickSaveAsync(view);

        Assert.Empty(view.FindComponents<ConfirmDialog>());
        Assert.Equal(Original, (await System.IO.File.ReadAllTextAsync(File, Ct)).TrimEnd());
    }
}
