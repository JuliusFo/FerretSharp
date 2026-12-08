using FerretSharp.Core.Query;

namespace FerretSharp.Core.Scripts;

/// <summary>Why values do not make a run of a script (<see cref="ScriptRun.Prepare"/>); each caller words it for its reader.</summary>
public enum ScriptRunRefusal
{
    /// <summary>A value for a name the header has no parameter of.</summary>
    UnknownParameter,

    /// <summary>Several values for a parameter without <c>list</c>.</summary>
    OneValueOnly,

    /// <summary>The values do not fit the list (too many, a spread name taken): <see cref="ScriptRunProblem.Detail"/> says why.</summary>
    ListDoesNotFit,
}

/// <param name="Parameter">The name it is about, as given.</param>
/// <param name="Detail">For <see cref="ScriptRunRefusal.ListDoesNotFit"/>: why, for the user (<see cref="SqlBindLists.Expand"/>).</param>
public sealed record ScriptRunProblem(ScriptRunRefusal Refusal, string Parameter, string? Detail = null);

/// <summary>
/// A script with values for the parameters of its header, ready to bind. Review 3.76.0 structure, A11: the cell menu
/// (<see cref="ScriptTargetRun"/>) and the agent's <c>run_script</c> built this each, and had drifted apart – a NULL value
/// and a name written with <c>:</c> only for the agent.
/// </summary>
/// <param name="Text">The script's SQL; a list parameter with several values spread over one bind per value.</param>
/// <param name="Variables">
/// One per parameter in the order of the header (one per spread bind for a list), typed by its <c>@param</c>; a value given
/// as null is a variable of type NULL. National follows the column at the run (<see cref="SqlBinds.FollowColumnsAsync"/>).
/// </param>
/// <param name="Missing">Parameters without a value, except NULL ones: the editor asks for them, the agent refuses.</param>
/// <param name="Spread">A list was spread (<see cref="SqlBindLists"/>): the text is no longer the file's.</param>
public sealed record ScriptRun(string Text, IReadOnlyList<SqlVariable> Variables, IReadOnlyList<ScriptParameter> Missing, bool Spread)
{
    /// <summary>
    /// The run of <paramref name="text"/> with <paramref name="values"/> per parameter name (any case, with or without
    /// <c>:</c>; a null value is NULL). A parameter without values gets its <paramref name="remembered"/> text or none and
    /// counts as missing. Null with <paramref name="problem"/> if the values do not fit the header.
    /// </summary>
    public static ScriptRun? Prepare(
        string text, IReadOnlyList<ScriptParameter> parameters, IReadOnlyDictionary<string, IReadOnlyList<string?>> values,
        IReadOnlyDictionary<string, string>? remembered, out ScriptRunProblem? problem)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Keys.FirstOrDefault(k => !parameters.Any(p => Same(p.Name, k))) is { } unknown)
        {
            problem = new ScriptRunProblem(ScriptRunRefusal.UnknownParameter, unknown);
            return null;
        }

        var variables = new List<SqlVariable>();
        var missing = new List<ScriptParameter>();
        var spread = false;
        foreach (var parameter in parameters)
        {
            var given = values.FirstOrDefault(kv => Same(parameter.Name, kv.Key)).Value;
            if (given is null or { Count: 0 })
            {
                var typed = remembered?.FirstOrDefault(kv => Same(parameter.Name, kv.Key)).Value;
                variables.Add(new SqlVariable(parameter.Name, parameter.Type, typed ?? ""));
                if (parameter.Type != SqlVariableType.Null)
                {
                    missing.Add(parameter);
                }

                continue;
            }

            if (given.Count > 1 && !parameter.List)
            {
                problem = new ScriptRunProblem(ScriptRunRefusal.OneValueOnly, parameter.Name);
                return null;
            }

            IReadOnlyList<string> names = [parameter.Name];
            if (given.Count > 1)
            {
                // The other parameters keep their binds: no spread name may be one of them (review WP-84, K3).
                if (SqlBindLists.Expand(text, parameter.Name, given.Count, out var refusal, parameters.Where(p => p != parameter).Select(p => p.Name)) is not { } list)
                {
                    problem = new ScriptRunProblem(ScriptRunRefusal.ListDoesNotFit, parameter.Name, refusal);
                    return null;
                }

                (text, names, spread) = (list.Text, list.Names, true);
            }

            variables.AddRange(names.Select((name, i) => given[i] is { } value
                ? new SqlVariable(name, parameter.Type, value)
                : new SqlVariable(name, SqlVariableType.Null, "")));
        }

        problem = null;
        return new ScriptRun(text, variables, missing, spread);
    }

    private static bool Same(string name, string given) => string.Equals(name, given.TrimStart(':'), StringComparison.OrdinalIgnoreCase);
}
