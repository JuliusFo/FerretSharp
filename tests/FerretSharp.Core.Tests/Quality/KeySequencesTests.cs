using FerretSharp.Core.Quality;

namespace FerretSharp.Core.Tests.Quality;

/// <summary>Which sequence fills which key, and when it is behind (WP-43; what Oracle answers: SequenceDriftTests).</summary>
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
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public void A_descending_or_cycling_sequence_is_not_compared(int by, bool cycles)
    {
        var sequence = Of([Sequence("SEQ_A", by: by, cycles: cycles)], [Key("A", "SEQ_A.NEXTVAL")])[0];

        Assert.False(sequence.IsComparable);
        Assert.False(new SequenceFinding(sequence, 500, sequence.Targets[0]).IsBehind);
    }

    [Fact]
    public void The_statement_starts_a_step_above_the_highest_key_and_leaves_an_identity_to_its_column()
    {
        var plain = Of([Sequence("SEQ_A", by: 5)], [Key("A", "SEQ_A.NEXTVAL")])[0];
        var identity = Of([Sequence("ISEQ$$_1")], [Key("B", identity: "ISEQ$$_1")])[0];

        Assert.Equal("ALTER SEQUENCE \"SHOP\".\"SEQ_A\" RESTART START WITH 9417",
            QualityDdl.Restart("SHOP", new(plain, 9412.5m, plain.Targets[0]))!.Sql);
        Assert.Equal("ALTER TABLE \"SHOP\".\"B\" MODIFY (\"ID\" GENERATED ALWAYS AS IDENTITY (START WITH LIMIT VALUE))",
            QualityDdl.Restart("SHOP", new(identity, 500, identity.Targets[0]))!.Sql);
        Assert.Null(QualityDdl.Restart("SHOP", new(plain, null, plain.Targets[0])));
    }

    [Fact]
    public void Both_statements_pass_the_schema_path()
    {
        var plain = Of([Sequence("SEQ_A")], [Key("A", "SEQ_A.NEXTVAL")])[0];
        var foreignKey = new Core.Schema.ForeignKeyInfo("FK_A", new("SHOP", "A"), ["B_ID"], new("SHOP", "B"), ["ID"], Core.Schema.FkSource.Declared);

        Assert.Equal("ALTER TABLE \"SHOP\".\"A\" ENABLE VALIDATE CONSTRAINT \"FK_A\"", QualityDdl.Enable(foreignKey).Sql);
        Assert.True(Core.Oracle.OracleSession.IsDdlStatement(QualityDdl.Enable(foreignKey).Sql));
        Assert.True(Core.Oracle.OracleSession.IsDdlStatement(QualityDdl.Restart("SHOP", new(plain, 1, plain.Targets[0]))!.Sql));
    }
}
