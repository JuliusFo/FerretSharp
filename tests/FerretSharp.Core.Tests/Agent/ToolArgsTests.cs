using System.Text.Json;
using FerretSharp.Core.Agent;
using FerretSharp.Mcp;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// The arguments an agent sends, read by <see cref="ToolArgs"/>: foreign JSON, so a wrong type, a name twice or too many
/// entries is the agent's mistake and comes back as an <see cref="AgentException"/> (review 3.75.0, C7: the value objects
/// and the duplicate checks were never reached).
/// </summary>
public sealed class ToolArgsTests
{
    private static ToolArgs Args(string json) =>
        new(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json));

    [Fact]
    public void Script_values_take_text_null_and_lists_by_parameter_without_the_colon()
    {
        var values = Args("""{"v":{":Id":5,"name":"Meier","none":null,"ids":[1,"2",null,true]}}""").ScriptValues("v")!;

        Assert.Equal(["5"], values["ID"]);
        Assert.Equal(["Meier"], values["name"]);
        Assert.Equal([null], values["none"]);
        Assert.Equal(["1", "2", null, "true"], values["ids"]);
        Assert.Null(Args("{}").ScriptValues("v"));
    }

    [Fact]
    public void Binds_take_text_numbers_and_null_by_name()
    {
        var binds = Args("""{"b":{"id":12.5,"name":"Meier","none":null}}""").Binds("b")!;

        Assert.Equal(12.5m, binds["id"]);
        Assert.Equal("Meier", binds["name"]);
        Assert.Null(binds["none"]);
        Assert.Null(Args("{}").Binds("b"));
    }

    [Fact]
    public void Filters_take_one_value_many_values_or_none_and_changes_their_key_and_values()
    {
        var filters = Args("""{"f":[{"column":"ID","op":"in","values":[1,2]},{"column":"NAME","op":"eq","value":"Meier"},{"column":"X","op":"null"}]}""").Filters("f");
        var change = Assert.Single(Args("""{"c":[{"op":"update","key":{"ID":1},"values":{"NAME":"Meier","ORT":null}}]}""").Changes("c"));

        Assert.Equal(["ID in 1,2", "NAME eq Meier", "X null "], filters.Select(f => $"{f.Column} {f.Op} {string.Join(',', f.Values)}"));
        Assert.Equal("update", change.Op);
        Assert.Equal([new AgentNamedValue("ID", "1")], change.Key);
        Assert.Equal([new AgentNamedValue("NAME", "Meier"), new AgentNamedValue("ORT", null)], change.Values);
        Assert.Null(Assert.Single(Args("""{"c":[{"op":"delete","key":{"ID":1}}]}""").Changes("c")).Values);
    }

    /// <summary>Each case is one mistake of an agent; the message names what is wrong.</summary>
    [Theory]
    [InlineData("script", """{"v":[1]}""", "must be an object of values by parameter name")]
    [InlineData("script", """{"v":{"id":1,":ID":2}}""", "The parameter \":ID\" is given twice")]
    [InlineData("script", """{"v":{"id":{"x":1}}}""", "must hold strings, numbers or booleans")]
    [InlineData("binds", """{"v":"id"}""", "must be an object of bind values by name")]
    [InlineData("binds", """{"v":{"id":true}}""", "The bind \"id\" must be a string, a number or null")]
    [InlineData("binds", """{"v":{"id":1,"id":2}}""", "The bind \"id\" is given twice")]
    [InlineData("changes", """{"v":[{"op":"update","key":{"ID":1,"id":2}}]}""", "The column \"id\" is given twice")]
    [InlineData("changes", """{"v":[{"op":"update","values":[1]}]}""", "\"values\" must be an object of values by column")]
    [InlineData("changes", """{"v":[1]}""", "must be an array of objects")]
    [InlineData("filters", """{"v":{"column":"ID"}}""", "must be an array of objects")]
    [InlineData("filters", """{"v":[{"column":["ID"],"op":"eq"}]}""", "must hold strings, numbers or booleans")]
    [InlineData("names", """{"v":"ID"}""", "must be an array of strings")]
    [InlineData("number", """{"v":1.5}""", "must be an integer")]
    [InlineData("flag", """{"v":"yes"}""", "must be true or false")]
    public void A_wrong_argument_is_the_agent_s_mistake(string read, string json, string expected)
    {
        var args = Args(json);

        var error = Assert.Throws<AgentException>(() => Read(args, read));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("script")]
    [InlineData("names")]
    [InlineData("filters")]
    public void More_entries_than_the_limit_are_refused(string read)
    {
        var items = string.Join(",", Enumerable.Range(0, ToolArgs.MaxItems + 1));
        var json = read switch
        {
            "filters" => $$"""{"v":[{"column":"C","op":"in","values":[{{items}}]}]}""",
            "script" => $$$"""{"v":{"ids":[{{{items}}}]}}""",
            _ => $$"""{"v":[{{items}}]}""",
        };

        var error = Assert.Throws<AgentException>(() => Read(Args(json), read));

        Assert.Contains($"holds more than {ToolArgs.MaxItems} entries", error.Message, StringComparison.Ordinal);
    }

    private static object? Read(ToolArgs args, string read) => read switch
    {
        "script" => args.ScriptValues("v"),
        "binds" => args.Binds("v"),
        "changes" => args.Changes("v"),
        "filters" => args.Filters("v"),
        "names" => args.Names("v"),
        "number" => args.Number("v", 0),
        "flag" => args.Flag("v"),
        _ => throw new ArgumentOutOfRangeException(nameof(read)),
    };

}
