using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// The filter presets of all tables (WP-37), for every connection: a preset is keyed by the table name without owner.
/// Read once; until a read succeeded nothing is written, so a file that was locked or broken at the start keeps the
/// presets it holds. Used from the UI thread only.
/// </summary>
public sealed class FilterPresetService(FilterPresetStore store, ILogger<FilterPresetService> logger)
{
    private IReadOnlyList<FilterPreset> _presets = [];
    private bool _loaded;
    private Task? _loading;

    /// <summary>Raised after the presets were read or changed.</summary>
    public event Action? Changed;

    /// <summary>Why the presets could not be read; null if fine. Opening the menu again tries again.</summary>
    public string? LoadError { get; private set; }

    /// <summary>
    /// Reads the file unless it was read already; after an error it tries again. Callers at the same time (every restored
    /// tab's filter bar) share one read.
    /// </summary>
    public Task EnsureLoadedAsync()
    {
        if (!_loaded && _loading is not { IsCompleted: false })
        {
            _loading = LoadAsync(); // ended without success (or never started): read again
        }

        return _loaded ? Task.CompletedTask : _loading!;
    }

    private async Task LoadAsync()
    {
        try
        {
            _presets = await store.LoadAsync(CancellationToken.None);
            _loaded = true;
            LoadError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Filter presets could not be read from {File}", store.FilePath);
            LoadError = ex.Message;
        }

        Changed?.Invoke();
    }

    /// <summary>The presets of <paramref name="table"/>, by name.</summary>
    public IReadOnlyList<FilterPreset> For(TableSummary table)
    {
        var key = FilterPresets.TableKey(table);
        return _presets.Where(p => p.Table == key).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The preset of <paramref name="table"/> with this name (ignoring case), if there is one.</summary>
    public FilterPreset? Find(TableSummary table, string name) => For(table).FirstOrDefault(p => FilterPresets.SameName(p.Name, name));

    /// <summary>
    /// Saves a new preset; one of the table with the same name is replaced (the caller asked first). The preset, or the
    /// error to show.
    /// </summary>
    public async Task<(FilterPreset? Preset, string? Error)> SaveAsync(
        TableSummary table, string name, IReadOnlyList<FilterCondition> filters, IReadOnlyList<SortSpec> sorts)
    {
        if (FilterPresets.NameProblem(name) is { } problem)
        {
            return (null, problem);
        }

        FilterPreset? preset = null;
        var error = await WriteAsync(presets =>
        {
            var existing = Find(table, name);
            preset = new FilterPreset(existing?.Id ?? Guid.NewGuid(), name.Trim(), FilterPresets.TableKey(table), filters, sorts);
            return presets.Where(p => p.Id != preset.Id).Append(preset);
        });
        return error is null ? (preset, null) : (null, error);
    }

    /// <returns>The error to show, or null.</returns>
    public async Task<string?> RenameAsync(FilterPreset preset, string name)
    {
        if (FilterPresets.NameProblem(name) is { } problem)
        {
            return problem;
        }

        var taken = false; // asked once it is this change's turn: another window may just be giving the same name
        var error = await WriteAsync(presets =>
        {
            taken = presets.Any(p => p.Table == preset.Table && p.Id != preset.Id && FilterPresets.SameName(p.Name, name));
            return taken ? presets : presets.Select(p => p.Id == preset.Id ? p with { Name = name.Trim() } : p);
        });
        return error ?? (taken ? TextFormat.Format(GridText.Presets_NameTaken, name.Trim()) : null);
    }

    /// <returns>The error to show, or null.</returns>
    public Task<string?> DeleteAsync(FilterPreset preset) => WriteAsync(presets => presets.Where(p => p.Id != preset.Id));

    /// <summary>One change at a time (two tabs or windows): each starts from the list the one before left.</summary>
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <param name="change">
    /// The new list from the current one – worked out only once it is this change's turn: from the list before, a change made while
    /// another was still being saved put that one back (review 3.83.0, A26).
    /// </param>
    private async Task<string?> WriteAsync(Func<IReadOnlyList<FilterPreset>, IEnumerable<FilterPreset>> change)
    {
        if (!_loaded)
        {
            return LoadError ?? GridText.Presets_NotLoaded;
        }

        await _writing.WaitAsync();
        try
        {
            IReadOnlyList<FilterPreset> presets = [.. change(_presets)];
            await store.SaveAsync(presets, CancellationToken.None);
            _presets = presets;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Filter presets could not be saved to {File}", store.FilePath);
            return TextFormat.Format(CommonText.SaveFailed, ex.Message);
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
        return null;
    }
}
