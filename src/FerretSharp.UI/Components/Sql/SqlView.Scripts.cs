using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.Components.Sql;

/// <summary>What the bar above a script tab says.</summary>
public enum ScriptNoticeKind { Info, Error, ChangedOnDisk, Missing }

/// <summary>A message about the tab's script file; <see cref="FileHash"/> is the file on disk for <see cref="ScriptNoticeKind.ChangedOnDisk"/>.</summary>
/// <param name="Help">The notice links to the help on scripts (unusable header lines, WP-89).</param>
public sealed record ScriptNotice(ScriptNoticeKind Kind, string Text, string? FileHash = null, bool Help = false);

/// <summary>A question before a script file is replaced.</summary>
public enum ScriptConfirm { ReplaceExisting, OverwriteChanged }

/// <summary>
/// WP-77: SQL scripts in the SQL editor – save the tab, the selection or a statement of the history as a script, insert a
/// script at the cursor, and keep a tab linked to its file: saved only by "Save", reloaded quietly when the file changed on
/// disk and the tab has no changes of its own, otherwise asked.
/// </summary>
public partial class SqlView
{
    [Inject]
    private ScriptLibrary Library { get; set; } = null!;

    [Inject]
    private IFileReveal FileReveal { get; set; } = null!;

    private bool _scriptsOpen;
    private ScriptNotice? _scriptNotice;
    private ScriptSaveDraft? _save;
    private string? _saveError;
    private bool _saving;
    private ScriptConfirm? _scriptConfirm;

    /// <summary>The file as last looked at (time, length): the library reports every folder's change, the hash is read only when this one changed.</summary>
    private (DateTime Written, long Length)? _checkedStamp;

    /// <summary>A change on disk the user chose to keep their own text over ("Keep"): not asked again for the same file.</summary>
    private string? _keptHash;

    /// <summary>Whether the tab bar showed the tab as changed against its file, as of the last render.</summary>
    private bool _shownScriptChanged;

    /// <summary>
    /// The tab bar draws the dot of a changed script tab too, and renders only with the shell: told when the dot comes or
    /// goes – not on every keystroke (the shell renders every mounted tab of every connection).
    /// </summary>
    protected override void OnAfterRender(bool firstRender)
    {
        var changed = Tab.ScriptChanged;
        if (changed != _shownScriptChanged)
        {
            _shownScriptChanged = changed;
            if (!firstRender)
            {
                Shell.NotifyChanged(); // the tab bar asks the tab itself whenever it renders
            }
        }
    }

    private string SaveTitle => Tab.Script is { } link
        ? TextFormat.Format(ScriptViewText.SqlView_SaveTitle, link.Path) + Shortcuts.Hint(ShortcutAction.SaveScript)
        : ScriptViewText.SqlView_SaveNewTitle + Shortcuts.Hint(ShortcutAction.SaveScript);

    /// <summary>
    /// The menu beside "Save". Its entries run inside the menu's own handler, which renders only the menu: each renders this
    /// view afterwards, or the dialog it opens would show only at the next render (E2E of WP-77).
    /// </summary>
    private IReadOnlyList<MoreMenuItem> ScriptMenu =>
    [
        Tab.Script is null
            ? new MoreMenuItem(ScriptViewText.Menu_SaveWindow, Rendering(SaveWindowAsAsync)) { Strong = true }
            : new MoreMenuItem(ScriptViewText.Menu_SaveAs, Rendering(SaveWindowAsAsync)),
        new MoreMenuItem(ScriptViewText.Menu_SaveSelection, Rendering(SaveSelectionAsync)) { Title = ScriptViewText.Menu_SaveSelectionTitle },
        new MoreMenuItem(ScriptViewText.Menu_Reveal, Rendering(RevealScriptFileAsync), Tab.Script is not null && RootOf(Tab.Script) is not null) { SeparatorBefore = true },
    ];

    /// <summary>
    /// Entries in the editor's own context menu (right click on a selection). They run in a JS callback: each renders this
    /// view afterwards, like the menu entries.
    /// </summary>
    private IReadOnlyList<MonacoEditor.EditorAction> EditorActions => _editorActions ??=
    [
        new("save-selection", ScriptViewText.Menu_SaveSelection, Rendering(SaveSelectionAsync)),
    ];

    private IReadOnlyList<MonacoEditor.EditorAction>? _editorActions;

    private Func<Task> Rendering(Func<Task> action) => async () =>
    {
        await action();
        StateHasChanged();
    };

    private string ScriptLinkTitle(ScriptLink link) => RootOf(link) is { } root
        ? TextFormat.Format(ScriptViewText.SqlView_LinkTitle, ScriptTree.RootLabel(root), link.Path)
        : TextFormat.Format(ScriptViewText.SqlView_LinkNoRoot, link.Path);

    /// <summary>The folder a link names among those of this connection; null if the connection has no such folder (any more).</summary>
    private ScriptRoot? RootOf(ScriptLink link) => ScriptRoots.Find(Library.RootsFor(Active.Profile), link.Root, link.Group);

    private IReadOnlyList<string> FoldersOf(ScriptRoot root) =>
        Library.For(Active.Profile).FirstOrDefault(s => s.Root == root)?.Folders ?? [];

    private void ToggleScripts()
    {
        _scriptsOpen = !_scriptsOpen;
        _historyOpen &= !_scriptsOpen; // one panel beside the editor at a time
    }

    /// <summary>How long saving waits for the types of binds typed just now; later they come all the same.</summary>
    private static readonly TimeSpan TypesWait = TimeSpan.FromSeconds(2);

    /// <summary>The editor's text now (it reports changes only after a pause).</summary>
    private async Task<string> CurrentTextAsync()
    {
        if (_editor is not null && await _editor.GetTextAsync() is { } text && text != Tab.Text)
        {
            Tab.Text = text;
            FollowBinds(text);
            var types = SuggestTypesAsync();
            Fire(() => types);
            await Task.WhenAny(types, Task.Delay(TypesWait)); // a new bind's column may have to be read, over a silent VPN for long (A11)
        }

        return Tab.Text;
    }

    // ---- save ----

    /// <summary>"Save": into the linked file, else as a new script (the dialog).</summary>
    private async Task SaveScriptAsync()
    {
        // One after the other: the second save met the file the first one just wrote, and asked about a change "on disk" (A6).
        if (_savingLinked)
        {
            _saveAgain = true;
            return;
        }

        _savingLinked = true;
        try
        {
            do
            {
                _saveAgain = false;
                await SaveOnceAsync();
            }
            while (_saveAgain && _scriptConfirm is null && _save is null);
        }
        finally
        {
            (_savingLinked, _saveAgain) = (false, false);
        }
    }

    private bool _savingLinked;
    private bool _saveAgain;

    private async Task SaveOnceAsync()
    {
        var text = await CurrentTextAsync();
        if (Tab.Script is not { } link)
        {
            OpenSaveDialog(new ScriptSaveRequest(ScriptSaveSource.Window, text, Tab.Variables, SuggestedName()));
            return;
        }

        if (RootOf(link) is not { } root)
        {
            // The group's folder is no longer set, or the connection is in another group: save elsewhere.
            _scriptNotice = new(ScriptNoticeKind.Error, TextFormat.Format(ScriptViewText.Notice_NoRoot, link.Path));
            OpenSaveDialog(new ScriptSaveRequest(ScriptSaveSource.Window, text, Tab.Variables, link.Name, link));
            return;
        }

        // The bar said the file is gone and "Save creates it again": no question about a change on disk then (E2E of WP-77). Created new,
        // never replaced: if it is there after all – back from another branch –, it asks (deep review 3.84.0 sql-tools, A2).
        await WriteLinkedAsync(root, link, text, _scriptNotice?.Kind == ScriptNoticeKind.Missing ? ScriptWriteMode.New : ScriptWriteMode.Update);
    }

    private async Task SaveWindowAsAsync()
    {
        var text = await CurrentTextAsync();
        OpenSaveDialog(new ScriptSaveRequest(ScriptSaveSource.Window, text, Tab.Variables, Tab.Script?.Name ?? SuggestedName(), Tab.Script));
    }

    /// <summary>The selection – or, without one, the statement at the cursor.</summary>
    private async Task SaveSelectionAsync()
    {
        if (_editor is null || await _editor.GetRunContextAsync() is not { } context)
        {
            return;
        }

        var text = context.End > context.Start
            ? context.Text[context.Start..context.End]
            : SqlScript.StatementAt(context.Text, context.Start, context.End)?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _scriptNotice = new(ScriptNoticeKind.Info, ScriptViewText.Notice_NothingSelected);
            return;
        }

        OpenSaveDialog(new ScriptSaveRequest(ScriptSaveSource.Selection, text.Trim(), Tab.Variables, ""));
    }

    private void SaveHistoryEntry(SqlHistoryEntry entry) =>
        OpenSaveDialog(new ScriptSaveRequest(ScriptSaveSource.History, entry.Sql, entry.Variables, ""));

    /// <summary>The tab's title as the name of a new script, unless it is one FerretSharp made up ("SQL 3").</summary>
    private string SuggestedName() =>
        Tab.Title.StartsWith("SQL ", StringComparison.Ordinal) && int.TryParse(Tab.Title[4..], System.Globalization.CultureInfo.InvariantCulture, out _)
            ? ""
            : Tab.Title;

    private void OpenSaveDialog(ScriptSaveRequest request)
    {
        var draft = new ScriptSaveDraft(request, Library.RootsFor(Active.Profile));
        if (request.Source == ScriptSaveSource.Window && _keptSaveInputs is { } kept)
        {
            draft.Take(kept); // entered before the help was opened from the dialog (review WP-89, 7)
        }

        (_save, _saveError, _saving, _keptSaveInputs) = (draft, null, false, null);
    }

    /// <summary>The entries of a save dialog closed for the help (<see cref="ShowHelpFromSave"/>); the next dialog of the tab takes them.</summary>
    private ScriptSaveInputs? _keptSaveInputs;

    private void CloseSaveDialog() => (_save, _saveError, _scriptConfirm) = (null, null, null);

    /// <summary>
    /// Cancel, ✕ or Esc in the save dialog – not while the file is written: its error or the question "replace?" would have
    /// no dialog to go to, and "Replace" did nothing (review WP-89, found before).
    /// </summary>
    private void CancelSaveDialog()
    {
        if (!_saving)
        {
            CloseSaveDialog();
        }
    }

    /// <summary>Writes the dialog's script; a file of that name is replaced only after asking.</summary>
    private async Task SaveDraftAsync(bool replace)
    {
        if (_save is not { CanSave: true } draft || _saving)
        {
            return;
        }

        (_saving, _saveError) = (true, null);
        try
        {
            var (root, path, header, save) = (draft.Root, draft.Path, draft.Header, draft.Save);
            ScriptWrite result;
            try
            {
                result = await ScriptFiles.WriteAsync(root.Path, path, header, save.Body, replace ? ScriptWriteMode.Replace : ScriptWriteMode.New, null,
                    CancellationToken.None, createRoot: root.Kind == ScriptRootKind.Personal);
            }
            catch (RefusedException ex)
            {
                _saveError = ex.Message;
                return;
            }

            if (result.Outcome == ScriptWriteOutcome.Exists)
            {
                _scriptConfirm = ScriptConfirm.ReplaceExisting;
                return;
            }

            _save = null;
            if (draft.Request.Source == ScriptSaveSource.Window)
            {
                // The tab now shows the file: named after it, saved only by "Save" from here on.
                var linked = ScriptLink.To(root, path, header, save.SavedText, result.FileHash!);
                Tab.Script = linked;
                (_checkedStamp, _keptHash) = (null, null);
                // Renders the shell: the tab bar shows the new name, cut to fit a tab title (review WP-77, K5).
                Shell.RenameTab(Tab, Workspace.FitName(ScriptPaths.NameOf(path)));
                _scriptNotice = HeaderNotice(save);
                var shown = await ShowSavedAsync(save, draft.Request.Text);
                if (Tab.Script == linked)
                {
                    Tab.Script = save.LinkAfter(linked, shown);
                }
            }
            else
            {
                _scriptNotice = HeaderNotice(save)
                                ?? new(ScriptNoticeKind.Info, TextFormat.Format(ScriptViewText.Notice_Saved, ScriptPaths.NameOf(path), ScriptTree.RootLabel(root)));
            }

            Fire(() => Library.RefreshAsync()); // all folders are read again: the dialog does not wait for them (review WP-77, M4)
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Writes the tab into its file; a file changed on disk since it was read is replaced only after asking.</summary>
    private async Task WriteLinkedAsync(ScriptRoot root, ScriptLink link, string text, ScriptWriteMode mode)
    {
        var save = link.SaveOf(text, Tab.Variables);
        ScriptWrite result;
        try
        {
            result = await ScriptFiles.WriteAsync(root.Path, link.Path, save.Header, save.Body, mode, link.FileHash, CancellationToken.None,
                createRoot: root.Kind == ScriptRootKind.Personal);
        }
        catch (RefusedException ex)
        {
            _scriptNotice = new(ScriptNoticeKind.Error, ex.Message);
            if (_disposed)
            {
                Shell.Notify(ex.Message, level: NoticeLevel.Warning, on: Shell.SourceOf(Tab.WorkspaceId)); // the tab was closed while it wrote (A10)
            }

            return;
        }

        if (result.Outcome != ScriptWriteOutcome.Written && _disposed)
        {
            Shell.Notify(TextFormat.Format(ScriptViewText.Notice_NotSavedChanged, link.Path), level: NoticeLevel.Warning, on: Shell.SourceOf(Tab.WorkspaceId));
            return;
        }

        if (result.Outcome != ScriptWriteOutcome.Written)
        {
            _scriptConfirm = ScriptConfirm.OverwriteChanged;
            return;
        }

        Tab.Script = ScriptLink.To(root, link.Path, save.Header, save.SavedText, result.FileHash!);
        (_checkedStamp, _keptHash, _scriptNotice) = (null, null, HeaderNotice(save));
        var linked = Tab.Script;
        var shown = await ShowSavedAsync(save, text);
        if (Tab.Script == linked)
        {
            Tab.Script = save.LinkAfter(linked, shown);
        }

        Fire(() => Library.RefreshAsync());
    }

    /// <summary>
    /// The tab after saving <paramref name="saved"/>: the <c>@param</c> and <c>@description</c> lines typed at the top went
    /// into variables and description, the file's targets of a tab from an older workspace joined the text
    /// (fix-script-header-in-editor). Writing takes a while on a share over the VPN: what was typed meanwhile – text or a
    /// variable's value – stays (review fix-script-header-in-editor, 1). True if the tab got <see cref="ScriptSave.Text"/>.
    /// </summary>
    private async Task<bool> ShowSavedAsync(ScriptSave save, string saved)
    {
        var current = _editor is not null && await _editor.GetTextAsync() is { } now ? now : Tab.Text;
        var text = save.TextFor(current, saved);
        if (text is not null)
        {
            Tab.Text = text;
            if (_editor is not null)
            {
                await _editor.SetTextAsync(text);
            }
        }

        Tab.Variables = ScriptHeaders.Apply(Tab.Variables, save.Typed); // the variables as they are now
        await UpdateVariablesAsync(Tab.Text);
        Shell.MarkDirty();
        return text is not null || save.Text == saved;
    }

    /// <summary>Header lines at the top of the text that were saved but cannot be used (a target whose bind the SQL lacks): said at once.</summary>
    private static ScriptNotice? HeaderNotice(ScriptSave save) => save.Problems.Count == 0
        ? null
        : new(ScriptNoticeKind.Error, TextFormat.Format(ScriptViewText.Notice_HeaderErrors, string.Join(" · ", save.Problems)), Help: true);

    private string ScriptConfirmText(ScriptConfirm question) => question == ScriptConfirm.ReplaceExisting && _save is { } draft
        ? TextFormat.Format(ScriptViewText.Confirm_ReplaceText, draft.Path, ScriptTree.RootLabel(draft.Root))
        : TextFormat.Format(ScriptViewText.Confirm_ChangedText, Tab.Script?.Path);

    private async Task ConfirmScriptAsync()
    {
        var question = _scriptConfirm;
        _scriptConfirm = null;
        if (question == ScriptConfirm.ReplaceExisting)
        {
            await SaveDraftAsync(replace: true);
        }
        else if (Tab.Script is { } link && RootOf(link) is { } root && !_savingLinked)
        {
            _savingLinked = true; // Ctrl+S meanwhile waits for it, too
            try
            {
                await WriteLinkedAsync(root, link, await CurrentTextAsync(), ScriptWriteMode.Replace);
            }
            finally
            {
                _savingLinked = false;
            }

            if (_saveAgain)
            {
                await SaveScriptAsync();
            }
        }
    }

    // ---- insert ----

    /// <summary>
    /// Inserts a script at the cursor or in place of the selection, the statement before it ended (decision of the user);
    /// its parameters join the variables, values already typed stay. The tab is not linked to the file.
    /// </summary>
    private async Task InsertScriptAsync(ScriptEntry script)
    {
        if (_editor is null)
        {
            return;
        }

        ScriptDocument document;
        try
        {
            document = await ScriptFiles.ReadAsync(script.Root.Path, script.Path, CancellationToken.None);
        }
        catch (RefusedException ex)
        {
            _scriptNotice = new(ScriptNoticeKind.Error, ex.Message);
            return;
        }

        var context = await _editor.GetRunContextAsync();
        var current = context?.Text ?? Tab.Text;
        var (text, start) = SqlScript.Insert(current, context?.Start ?? current.Length, context?.End ?? current.Length, document.Script.Body);
        Tab.Text = text;
        Tab.Variables = ScriptHeaders.AddTo(Tab.Variables, document.Script.Header.Parameters);
        await _editor.SetTextAsync(text);
        await UpdateVariablesAsync(text);
        Shell.MarkDirty();
        await _editor.RevealOffsetAsync(start);
    }

    // ---- the linked file on disk ----

    private void OnLibraryChanged() => Fire(CheckScriptFileAsync);

    private const int MaxCheckRetries = 5;

    private static readonly TimeSpan CheckRetry = TimeSpan.FromSeconds(2);

    /// <summary>How often the linked file could not be read in a row.</summary>
    private int _checkRetries;

    /// <summary>
    /// The number of the newest check: opening and every change of the library start one beside the others. An older one that ended last
    /// decided on the file of before – the notice that it is gone vanished, and "Save" asked whether to replace it (review 3.86.0, A4).
    /// </summary>
    private int _scriptCheck;

    /// <summary>Reads the file's hash; tests hold it.</summary>
    internal Func<string, string, CancellationToken, Task<string?>> ReadFileHash { get; set; } = ScriptFiles.FileHashAsync;

    /// <summary>
    /// Looks whether the linked file changed on disk (a <c>git pull</c>): without changes of the tab's own it is reloaded
    /// quietly, otherwise the bar asks "Reload / Keep" (decision of the user, 2026-11-08). A file that is gone is said so;
    /// "Save" creates it again.
    /// </summary>
    private async Task CheckScriptFileAsync()
    {
        if (Tab.Script is not { } link || RootOf(link) is not { } root)
        {
            return;
        }

        // Not listed is not gone: the list ends at a number of files, and a share may be out of reach. The file itself is asked (A2).
        var entry = Library.Find(root, link.Path);
        if (entry is null && Library.For(Active.Profile).FirstOrDefault(s => s.Root == root) is not { Loaded: true, Error: null })
        {
            return;
        }

        var stamp = entry is null ? ((DateTime, long)?)null : (entry.Written, entry.Length);
        if (stamp is not null && _checkedStamp == stamp)
        {
            return;
        }

        var check = ++_scriptCheck;
        bool Overtaken() => check != _scriptCheck || Tab.Script != link; // or saved or relinked meanwhile
        string? hash;
        try
        {
            hash = await ReadFileHash(root.Path, link.Path, CancellationToken.None);
        }
        catch (RefusedException) when (Overtaken())
        {
            return;
        }
        catch (RefusedException ex)
        {
            // In use for a moment (the pull still writes it): asked again, or the change was never seen – the list does not change any more (A7).
            _scriptNotice = new(ScriptNoticeKind.Error, ex.Message);
            StateHasChanged();
            CheckAgainSoon();
            return;
        }

        if (Overtaken())
        {
            return;
        }

        if (_checkRetries > 0)
        {
            _checkRetries = 0;
            _scriptNotice = _scriptNotice?.Kind == ScriptNoticeKind.Error ? null : _scriptNotice; // it can be read now
            StateHasChanged();
        }

        _checkedStamp = stamp;
        if (hash is null)
        {
            var folder = root.Kind == ScriptRootKind.Personal || await ScriptFiles.FolderExistsAsync(root.Path); // the first save creates the personal one
            if (Overtaken())
            {
                return;
            }

            _scriptNotice = folder
                ? new(ScriptNoticeKind.Missing, TextFormat.Format(ScriptViewText.Notice_Missing, link.Path))
                : new(ScriptNoticeKind.Error, TextFormat.Format(ScriptText.FolderMissing, root.Path));
            _checkedStamp = null;
            StateHasChanged();
            return;
        }

        if (hash == link.FileHash || hash == _keptHash)
        {
            // There again, also with the text the user chose to keep their own over: "Save" asks about that one.
            if (_scriptNotice?.Kind is ScriptNoticeKind.Missing || _scriptNotice?.Kind is ScriptNoticeKind.ChangedOnDisk && hash == link.FileHash)
            {
                _scriptNotice = null;
                StateHasChanged();
            }

            return;
        }

        // The editor reports typing only after a pause: decide on its text now (review WP-77, M3).
        var decidedOn = await CurrentTextAsync();
        if (Overtaken())
        {
            return;
        }

        if (!Tab.ScriptChanged)
        {
            if (!await ReloadAsync(root, link, quietlyOver: decidedOn, changedHash: hash))
            {
                _checkedStamp = null;
                CheckAgainSoon();
            }
        }
        else
        {
            _scriptNotice = new(ScriptNoticeKind.ChangedOnDisk, TextFormat.Format(ScriptViewText.Notice_ChangedOnDisk, link.Path), hash);
        }

        StateHasChanged();
    }

    private void CheckAgainSoon()
    {
        if (_checkRetries++ < MaxCheckRetries)
        {
            Fire(async () =>
            {
                await Task.Delay(CheckRetry);
                if (!_disposed)
                {
                    await CheckScriptFileAsync();
                }
            });
        }
    }

    private async Task ReloadFromDiskAsync()
    {
        if (Tab.Script is { } link && RootOf(link) is { } root)
        {
            await ReloadAsync(root, link, quietlyOver: null, changedHash: null);
        }
    }

    /// <summary>"Keep": the tab's text stays; "Save" still asks before replacing the changed file.</summary>
    private void KeepOwnText()
    {
        _keptHash = _scriptNotice?.FileHash;
        _scriptNotice = null;
    }

    /// <summary>The file's text and parameter types into the tab; values typed stay.</summary>
    /// <param name="quietlyOver">
    /// For the quiet reload: the text the tab had when it was found unchanged. Typed since (reading over the VPN takes a
    /// while), the bar asks instead of replacing it (review WP-77, M3). Null for "Reload", which the user chose.
    /// </param>
    /// <returns>False if the file could not be read.</returns>
    private async Task<bool> ReloadAsync(ScriptRoot root, ScriptLink link, string? quietlyOver, string? changedHash)
    {
        ScriptDocument document;
        try
        {
            document = await ScriptFiles.ReadAsync(root.Path, link.Path, CancellationToken.None);
        }
        catch (RefusedException ex)
        {
            _scriptNotice = new(ScriptNoticeKind.Error, ex.Message);
            return false;
        }

        if (Tab.Script != link)
        {
            return true; // saved or relinked meanwhile
        }

        if (quietlyOver is not null && _editor is not null && await _editor.GetTextAsync() is { } now
            && now.ReplaceLineEndings("\n") != quietlyOver.ReplaceLineEndings("\n"))
        {
            _scriptNotice = new(ScriptNoticeKind.ChangedOnDisk, TextFormat.Format(ScriptViewText.Notice_ChangedOnDisk, link.Path), changedHash);
            return true;
        }

        var script = document.Script;
        var text = ScriptHeaders.EditorText(script.Header, script.Body);
        Tab.Text = text;
        Tab.Variables = ScriptHeaders.Apply(Tab.Variables, script.Header.Parameters);
        Tab.Script = ScriptLink.To(root, link.Path, script.Header, text, document.FileHash);
        (_keptHash, _scriptNotice) = (null, null);
        if (_editor is not null)
        {
            await _editor.SetTextAsync(text);
        }

        await UpdateVariablesAsync(text);
        Shell.MarkDirty();
        return true;
    }

    private async Task RevealScriptFileAsync()
    {
        if (Tab.Script is { } link && RootOf(link) is { } root)
        {
            try
            {
                // Resolve looks at each part of the path: off the UI thread, a share may hang (review WP-77, K3).
                FileReveal.Reveal(await Task.Run(() => ScriptPaths.Resolve(root.Path, link.Path)));
            }
            catch (RefusedException ex)
            {
                _scriptNotice = new(ScriptNoticeKind.Error, ex.Message);
            }
        }
    }
}
