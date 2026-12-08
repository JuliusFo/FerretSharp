using FerretSharp.Core.Query;
using FerretSharp.Core.Scripts;

namespace FerretSharp.Core.Tests.Scripts;

/// <summary>
/// Review 3.76.0 structure, A11: one way from a script's header and the values given to the variables of a run – for the
/// cell menu (<c>ScriptTargetsTests</c>) and the agent's run_script (<c>AgentScriptToolsTests</c>), which had drifted apart.
/// </summary>
public sealed class ScriptRunTests
{
    private const string Body = "SELECT * FROM orders WHERE id = :id AND state IN (:states) AND note = :note AND closed = :closed";

    private static readonly ScriptParameter[] Parameters =
    [
        new("id", SqlVariableType.Number),
        new("states", SqlVariableType.Text, List: true),
        new("note", SqlVariableType.Text),
        new("closed", SqlVariableType.Null),
    ];

    private static ScriptRun? Prepare(Dictionary<string, IReadOnlyList<string?>> values, out ScriptRunProblem? problem,
        Dictionary<string, string>? remembered = null) =>
        ScriptRun.Prepare(Body, Parameters, values, remembered, out problem);

    [Fact]
    public void Names_match_in_any_case_and_with_a_colon_a_null_value_is_null_and_a_list_spreads()
    {
        var run = Prepare(new() { [":ID"] = ["7"], ["States"] = ["A", null], ["note"] = [null] }, out var problem)!;

        Assert.Null(problem);
        Assert.True(run.Spread);
        Assert.Contains("IN (:states_1, :states_2)", run.Text, StringComparison.Ordinal);
        Assert.Equal(
            [
                new SqlVariable("id", SqlVariableType.Number, "7"),
                new SqlVariable("states_1", SqlVariableType.Text, "A"),
                new SqlVariable("states_2", SqlVariableType.Null, ""),
                new SqlVariable("note", SqlVariableType.Null, ""),
                new SqlVariable("closed", SqlVariableType.Null, ""), // a NULL parameter needs no value
            ],
            run.Variables);
        Assert.Empty(run.Missing);
    }

    [Fact]
    public void A_parameter_without_a_value_is_missing_and_keeps_what_was_typed_before()
    {
        var run = Prepare(new() { ["states"] = ["A"] }, out _, new(StringComparer.OrdinalIgnoreCase) { ["ID"] = "4711" })!;

        Assert.False(run.Spread);
        Assert.Equal(Body, run.Text);
        Assert.Equal([Parameters[0], Parameters[2]], run.Missing);
        Assert.Equal(new SqlVariable("id", SqlVariableType.Number, "4711"), run.Variables[0]);
        Assert.Equal(new SqlVariable("note", SqlVariableType.Text, ""), run.Variables[2]);
    }

    [Fact]
    public void Values_that_do_not_fit_the_header_are_refused_with_a_code()
    {
        Assert.Null(Prepare(new() { ["nope"] = ["1"] }, out var unknown));
        Assert.Null(Prepare(new() { ["id"] = ["1", "2"] }, out var one));
        Assert.Null(Prepare(new() { ["states"] = [.. Enumerable.Range(0, SqlBindLists.MaxValues + 1).Select(i => (string?)i.ToString())] }, out var tooMany));

        Assert.Equal(new ScriptRunProblem(ScriptRunRefusal.UnknownParameter, "nope"), unknown);
        Assert.Equal(new ScriptRunProblem(ScriptRunRefusal.OneValueOnly, "id"), one);
        Assert.Equal((ScriptRunRefusal.ListDoesNotFit, "states"), (tooMany!.Refusal, tooMany.Parameter));
        Assert.False(string.IsNullOrEmpty(tooMany.Detail));
    }

    /// <summary>
    /// Review WP-84, K3: a spread name never takes the name of another parameter – also of one the text does not use (yet).
    /// </summary>
    [Fact]
    public void A_spread_name_leaves_the_other_parameters_alone()
    {
        ScriptParameter[] parameters = [new("s", SqlVariableType.Text, List: true), new("s_1", SqlVariableType.Text)];

        var run = ScriptRun.Prepare("SELECT 1 FROM dual WHERE a IN (:s)", parameters,
            new Dictionary<string, IReadOnlyList<string?>> { ["s"] = ["x", "y"], ["s_1"] = ["z"] }, null, out _)!;

        Assert.Equal(["v1_1", "v1_2", "s_1"], run.Variables.Select(v => v.Name));
        Assert.Equal("z", run.Variables[2].Value);
    }
}
