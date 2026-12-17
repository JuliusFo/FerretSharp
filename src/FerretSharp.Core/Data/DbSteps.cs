using System.Diagnostics;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.Core.Data;

/// <summary>
/// The steps of one measured action and what each did on the database (WP-86): a step lasts until the next one starts or
/// <see cref="Finish"/>. Loading the C# model and checking a schema shown from the cache log them so.
/// </summary>
/// <remarks>Thread-safe: steps may be reported from another thread (the model host's progress).</remarks>
public sealed class DbSteps(DbMeasure measure)
{
    private readonly List<LoadStep> _steps = [];
    private readonly Stopwatch _watch = new();
    private string? _current;
    private DbUse _usedBefore;

    /// <summary>Ends the step running, if any, and starts <paramref name="step"/>.</summary>
    public void Start(string step)
    {
        lock (_steps)
        {
            Close();
            _current = step;
            _usedBefore = measure.Use;
            _watch.Restart();
        }
    }

    /// <summary>Ends the step running; the steps so far.</summary>
    public IReadOnlyList<LoadStep> Finish()
    {
        lock (_steps)
        {
            Close();
            return [.. _steps];
        }
    }

    private void Close()
    {
        if (_current is { } step)
        {
            _steps.Add(new LoadStep(step, _watch.Elapsed) { Db = measure.Use - _usedBefore });
            _current = null;
        }
    }
}
