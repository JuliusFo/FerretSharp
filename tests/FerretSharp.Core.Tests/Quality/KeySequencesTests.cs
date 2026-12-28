using FerretSharp.Core.Quality;

namespace FerretSharp.Core.Tests.Quality;

/// <summary>Which sequence fills which key, and when it is behind (WP-43; what Oracle answers: DataQualityTests).</summary>
public sealed class KeySequencesTests
{
    private static SequenceInfo Sequence(string name, decimal last = 21, decimal by = 1, bool cycles = false) => new(name, last, by, 20, cycles);

    private static KeyColumn Key(string table, string? @default = null, string? identity = null, bool primary = true, string column = "ID") =>
        new(table, column, primary, identity, IdentityAlways: true, DefaultOnNull: false, @default);

    private static IReadOnlyList<KeySequence> Of(SequenceInfo[] sequences, KeyColumn[] keys, params TriggerSequence[] triggers) =>
        KeySequences.Of("SHOP", new(sequences, keys, triggers));

    [Theory]
    [InlineData("\"SHOP\".\"SEQ_A\".\"NEXTVAL\"", "SHOP", "SEQ_A")]
    [InlineData("\"SHOP\".\"ISEQ$$_73731\".nextval", "SHOP", "ISEQ$$_73731")]
    [InlineData("seq_a.nextval ", null, "SEQ_A")]
    [InlineData("\"seq a\".NEXTVAL /* key */", null, "seq a")]
    [InlineData("\"SHOP\".\"SEQ_A\".\"NEXTVAL\"*10", null, null)] // hands out other numbers
    [InlineData("\"SHOP\".\"SEQ_A\".\"CURRVAL\"", null, null)]
    [InlineData("1", null, null)]
    [InlineData(" ", null, null)]
    [InlineData(null, null, null)]
    public void A_default_names_its_sequence_only_if_it_is_nothing_else(string? text, string? owner, string? name)
    {
        var found = KeySequences.SequenceOf(text);

        Assert.Equal((owner, name), (found?.Owner, found?.Name));
    }

    [Fact]
    public void Identity_default_and_one_clear_trigger_are_assigned_the_rest_is_not()
    {
        var found = Of(
            [Sequence("ISEQ$$_1"), Sequence("SEQ_B"), Sequence("SEQ_C"), Sequence("SEQ_FREE"), Sequence("SEQ_D1"), Sequence("SEQ_D2")],
            [Key("A", identity: "ISEQ$$_1"), Key("B", "\"SHOP\".\"SEQ_B\".\"NEXTVAL\""), Key("C"), Key("D"), Key("E", "\"OTHER\".\"SEQ_FREE\".\"NEXTVAL\"")],
            new("C", "TRG_C", "ID", "SHOP", "SEQ_C"), new("D", "TRG_D", "ID", "SHOP", "SEQ_D1"), new("D", "TRG_D", "ID", "SHOP", "SEQ_D2"));

        Assert.Equal(
            [
                ("ISEQ$$_1", "A", SequenceLink.Identity), ("SEQ_B", "B", SequenceLink.Default), ("SEQ_C", "C", SequenceLink.Trigger),
                ("SEQ_D1", null, null), ("SEQ_D2", null, null), ("SEQ_FREE", null, null),
            ],
            found.Select(s => (s.Sequence.Name, s.Targets.SingleOrDefault()?.Key.Table, s.Targets.SingleOrDefault()?.Link)));
        Assert.Equal("TRG_C", found[2].Targets[0].Trigger);
    }

    /// <summary>Review 3.86.0, C9: the trigger uses the sequence of the same name in another schema; the own one would be set by its keys.</summary>
    [Fact]
    public void A_sequence_of_the_same_name_in_another_schema_is_not_the_own_one() =>
        Assert.Empty(Of([Sequence("SEQ_A")], [Key("A")], new TriggerSequence("A", "TRG_A", "ID", "OTHER", "SEQ_A"))[0].Targets);

    [Fact]
    public void A_trigger_only_guesses_for_the_primary_key_and_a_key_named_twice_counts_once()
    {
        var found = Of([Sequence("SEQ_A")], [Key("A", primary: false, column: "NR"), Key("A", "SEQ_A.NEXTVAL", primary: false), Key("A", "SEQ_A.NEXTVAL")],
            new TriggerSequence("A", "TRG_A", "NR", "SHOP", "SEQ_A"));

        Assert.Equal((SequenceLink.Default, true), (Assert.Single(found[0].Targets).Link, found[0].Targets[0].Key.IsPrimary));
    }

    /// <summary>Measured: LAST_NUMBER is the end of the cached block, so only a key at or above it is behind for sure.</summary>
    [Theory]
    [InlineData(21, true)]
    [InlineData(20, false)] // may be a drift inside the cache, looks like a sequence in order
    [InlineData(400, true)]
    [InlineData(null, false)]
    public void Behind_is_said_only_where_it_is_sure(int? highest, bool behind)
    {
        var sequence = Of([Sequence("SEQ_A")], [Key("A", "SEQ_A.NEXTVAL")])[0];

        Assert.Equal(behind, new SequenceFinding(sequence, highest, sequence.Targets[0]).IsBehind);
    }

    [Theory]
    [InlineData(-1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)] // its numbers have a prefix LAST_NUMBER does not have: every scalable one looked far behind (review WP-43, 4)
    public void A_descending_cycling_or_scalable_sequence_is_not_compared(int by, bool cycles, bool scalable)
    {
        var sequence = Of([Sequence("SEQ_A", by: by, cycles: cycles) with { IsScalable = scalable }], [Key("A", "SEQ_A.NEXTVAL")])[0];

        Assert.False(sequence.IsComparable);
        Assert.False(new SequenceFinding(sequence, 500, sequence.Targets[0]).IsBehind);
    }

    /// <summary>Two sites hand out odd and even numbers: the odd one goes on with odd ones, whatever the highest key is (review WP-43, 5).</summary>
    [Theory]
    [InlineData(21, 1, 500, 501)]
    [InlineData(21, 2, 500, 501)]
    [InlineData(21, 2, 501, 503)]
    [InlineData(21, 2, 21, 23)]
    [InlineData(21, 5, 9412.5, 9416)]
    public void The_new_start_is_the_first_of_its_own_numbers_above_the_highest_key(int last, int by, double highest, int start)
    {
        var sequence = Of([Sequence("SEQ_A", last, by)], [Key("A", "SEQ_A.NEXTVAL")])[0];

        Assert.Equal(start, new SequenceFinding(sequence, (decimal)highest, sequence.Targets[0]).StartWith);
    }

    [Fact]
    public void An_identity_column_keeps_its_step_and_cache_and_finds_the_highest_value_itself_where_that_is_one_of_its_numbers()
    {
        string Sql(decimal by, decimal cache)
        {
            var sequence = Of([Sequence("ISEQ$$_1", by: by) with { CacheSize = cache }], [Key("B", identity: "ISEQ$$_1")])[0];
            return QualityDdl.Restart("SHOP", new(sequence, 500, sequence.Targets[0]))!.Sql;
        }

        Assert.Equal("ALTER TABLE \"SHOP\".\"B\" MODIFY (\"ID\" GENERATED ALWAYS AS IDENTITY (START WITH LIMIT VALUE INCREMENT BY 1 CACHE 20))", Sql(1, 20));
        Assert.Equal("ALTER TABLE \"SHOP\".\"B\" MODIFY (\"ID\" GENERATED ALWAYS AS IDENTITY (START WITH 501 INCREMENT BY 10 NOCACHE))", Sql(10, 0));

        // Oracle's documentation: a new START WITH sets what is not named to its default (review WP-43, second pass).
        var limited = Of([Sequence("ISEQ$$_1") with { MinValue = 0, MaxValue = 99999, IsOrdered = true }], [Key("B", identity: "ISEQ$$_1")])[0];
        Assert.EndsWith("(START WITH LIMIT VALUE INCREMENT BY 1 MINVALUE 0 MAXVALUE 99999 CACHE 20 ORDER))", QualityDdl.Restart("SHOP", new(limited, 500, limited.Targets[0]))!.Sql);
    }

    /// <summary>The table that could not be read may hold higher keys: behind for sure, but nothing says how far (review WP-43, 3).</summary>
    [Fact]
    public void Nothing_is_offered_where_a_column_could_not_be_read_or_the_sequence_is_not_behind()
    {
        var sequence = Of([Sequence("SEQ_A")], [Key("A", "SEQ_A.NEXTVAL")])[0];
        var unread = new SequenceFinding(sequence, 500, sequence.Targets[0], "ORA-01187");

        Assert.True(unread.IsBehind);
        Assert.Null(QualityDdl.Restart("SHOP", unread));
        Assert.Null(QualityDdl.Restart("SHOP", new(sequence, 20, sequence.Targets[0])));
        Assert.Null(QualityDdl.Restart("SHOP", new(sequence, null, sequence.Targets[0])));
    }

    [Fact]
    public void Both_statements_pass_the_schema_path()
    {
        var plain = Of([Sequence("SEQ_A")], [Key("A", "SEQ_A.NEXTVAL")])[0];
        var foreignKey = new Core.Schema.ForeignKeyInfo("FK_A", new("SHOP", "A"), ["B_ID"], new("SHOP", "B"), ["ID"], Core.Schema.FkSource.Declared);

        Assert.Equal("ALTER TABLE \"SHOP\".\"A\" ENABLE VALIDATE CONSTRAINT \"FK_A\"", QualityDdl.Enable(foreignKey).Sql);
        Assert.True(Core.Oracle.OracleSession.IsDdlStatement(QualityDdl.Enable(foreignKey).Sql));
        Assert.True(Core.Oracle.OracleSession.IsDdlStatement(QualityDdl.Restart("SHOP", new(plain, 100, plain.Targets[0]))!.Sql));
    }
}
