using FerretSharp.Core.Connections;

namespace FerretSharp.UI.State;

/// <summary>One line of the environments dialog (WP-103), edited in place until the dialog saves.</summary>
public sealed class EnvironmentRow
{
    internal EnvironmentRow(ConnectionEnvironment environment)
    {
        Kind = environment.Kind;
        Name = environment.Name ?? "";
        Short = environment.Short ?? "";
        Color = environment.Color;
        IsProduction = environment.IsProduction;
    }

    public ConnectionKind Kind { get; }

    public bool IsBuiltIn => Kind.IsBuiltIn;

    /// <summary>Empty for a built-in environment: its translated name (shown as placeholder).</summary>
    public string Name { get; set; }

    /// <summary>Empty for a built-in environment: its default short label; for an own one: none.</summary>
    public string Short { get; set; }

    public int Color { get; set; }

    /// <summary>Fixed for the built-in environments (decision of the user, 2026-12-05).</summary>
    public bool IsProduction { get; set; }

    /// <summary>The flag can change: only on an own environment.</summary>
    public bool CanChangeProduction => !IsBuiltIn;

    internal ConnectionEnvironment ToEnvironment() =>
        new(Kind, string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(), IsBuiltIn && string.IsNullOrWhiteSpace(Short) ? null : Short.Trim(), Color,
            IsProduction);
}

/// <summary>
/// The list of environments as the dialog edits it (WP-103): rename, recolor, move, add, delete (not one that connections use,
/// never <see cref="ConnectionKind.Other"/>), the production flag of the own ones. Saving goes through
/// <see cref="ConnectionManager.SaveEnvironmentsAsync"/>; taking protection away asks first (<see cref="LoseProtection"/>).
/// </summary>
public sealed class EnvironmentsDraft
{
    private readonly List<EnvironmentRow> _rows;
    private readonly ConnectionEnvironments _saved;
    private readonly Func<IReadOnlyList<ConnectionProfile>> _profiles;

    /// <param name="current">
    /// Asked each time: another window may move a connection into an environment while the dialog is open, and it would lose its
    /// protection without being named.
    /// </param>
    public EnvironmentsDraft(ConnectionEnvironments saved, Func<IReadOnlyList<ConnectionProfile>> current)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(current);
        _saved = saved;
        _profiles = current;
        var profiles = current();
        _rows = [.. saved.All.Select(e => new EnvironmentRow(e))];
        // An environment connections use that the list does not hold (a file edited by hand, an import from an older version):
        // a line of its own, built-in as by default, an own one production, without a name and in a free color (it shows once
        // the flag goes) – else the dialog could never save ("still used") and nothing showed why (review WP-103).
        foreach (var kind in profiles.Select(p => p.Kind).Where(k => !saved.Contains(k)).Distinct())
        {
            _rows.Add(new EnvironmentRow(kind.IsBuiltIn ? ConnectionEnvironments.BuiltIn(kind) : new ConnectionEnvironment(kind, Color: FreeColor(), IsProduction: true)));
        }
    }

    public IReadOnlyList<EnvironmentRow> Rows => _rows;

    /// <summary>How many saved connections use the environment.</summary>
    public int CountOf(EnvironmentRow row) => _profiles().Count(p => p.Kind == row.Kind);

    /// <summary>Not while connections use it, and never Other (the import's neutral target).</summary>
    public bool CanDelete(EnvironmentRow row) => row.Kind != ConnectionKind.Other && CountOf(row) == 0;

    /// <summary>A new own environment at the end, in the first color no other uses (else the first), not production.</summary>
    public EnvironmentRow Add()
    {
        var row = new EnvironmentRow(new ConnectionEnvironment(ConnectionKind.NewCustom(), "", "", FreeColor()));
        _rows.Add(row);
        return row;
    }

    /// <summary>The first color no line uses, else the first.</summary>
    private int FreeColor()
    {
        var used = _rows.Select(r => r.Color).ToHashSet();
        var color = Enumerable.Range(1, ConnectionEnvironments.PaletteSize).FirstOrDefault(c => !used.Contains(c));
        return color == 0 ? 1 : color;
    }

    public void Delete(EnvironmentRow row)
    {
        if (CanDelete(row))
        {
            _rows.Remove(row);
        }
    }

    public bool CanMove(EnvironmentRow row, int by) => _rows.IndexOf(row) is var index && index >= 0 && index + by >= 0 && index + by < _rows.Count;

    /// <summary>Moves the line up (negative) or down; the lists sort connections of a group in this order.</summary>
    public void Move(EnvironmentRow row, int by)
    {
        if (!CanMove(row, by))
        {
            return;
        }

        var index = _rows.IndexOf(row);
        _rows.RemoveAt(index);
        _rows.Insert(index + by, row);
    }

    /// <summary>The list to save, as <see cref="ConnectionEnvironments.From"/> reads it.</summary>
    public IReadOnlyList<ConnectionEnvironment> ToList() => [.. _rows.Select(r => r.ToEnvironment())];

    /// <summary>What keeps the list from being saved; empty if it can be.</summary>
    public IReadOnlyList<string> Problems => ConnectionEnvironments.Problems(ToList(), _profiles().Select(p => p.Kind));

    /// <summary>
    /// The saved connections that are production now and would not be after saving – the dialog names them before it saves.
    /// </summary>
    public IReadOnlyList<ConnectionProfile> LoseProtection => _saved.LoseProtection(ConnectionEnvironments.From(ToList()), _profiles());

    /// <summary>Anything changed against the saved list.</summary>
    public bool Changed => !ConnectionEnvironments.From(ToList()).All.SequenceEqual(_saved.All);
}
