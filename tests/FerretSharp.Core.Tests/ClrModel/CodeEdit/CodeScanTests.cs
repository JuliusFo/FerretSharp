using FerretSharp.Core.ClrModel;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Finding an entity's class and configuration in the work clone by syntax (WP-41).</summary>
public sealed class CodeScanTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-clone");

    [Fact]
    public void A_configuration_counts_only_for_the_entity_its_file_sees_when_two_types_share_the_name()
    {
        var scan = CodeScan.Of(Root,
        [
            ("Kunde.cs", "namespace Shop.Entities;\npublic class Kunde;\n"),
            ("Dto.cs", "namespace Shop.Api;\npublic class Kunde;\n"),
            ("Mine.cs", "using Shop.Entities;\nclass A : IEntityTypeConfiguration<Kunde> { public void Configure(EntityTypeBuilder<Kunde> b) { } }\n"),
            // B stands in Shop.Api: that namespace's own Kunde comes before the global using, as in C#.
            ("Theirs.cs", "namespace Shop.Api;\nclass B : IEntityTypeConfiguration<Kunde> { public void Configure(EntityTypeBuilder<Kunde> b) { } }\n"),
            ("Qualified.cs", "class C : IEntityTypeConfiguration<Shop.Entities.Kunde> { public void Configure(EntityTypeBuilder<Shop.Entities.Kunde> b) { } }\n"),
            ("Global.cs", "global using Shop.Entities;\n"),
            ("Implicit.cs", "class D : IEntityTypeConfiguration<Kunde> { public void Configure(EntityTypeBuilder<Kunde> b) { } }\n"),
        ]);

        var sites = scan.ConfigurationsOf("Shop.Entities.Kunde");

        Assert.Equal(["A", "C", "D"], sites.Select(s => s.ClassName).Order(StringComparer.Ordinal));
        Assert.Equal(["Kunde.cs"], scan.TypesNamed("Shop.Entities.Kunde").Select(t => t.File.Relative));
    }

    [Fact]
    public void Nested_and_generic_types_are_named_as_the_model_names_them()
    {
        var scan = CodeScan.Of(Root, [("A.cs", "namespace Shop { namespace Inner { class Outer { class Kunde<T> { } } } }")]);

        Assert.Equal(["Shop.Inner.Outer", "Shop.Inner.Outer+Kunde`1"], scan.Types.Select(t => t.FullName));
    }

    [Fact]
    public void Only_files_naming_a_wanted_identifier_are_parsed_and_bin_obj_and_dot_folders_are_skipped()
    {
        using var clone = new TestFolder();
        foreach (var folder in new[] { "src", "src/bin", "src/obj", ".git" })
        {
            Directory.CreateDirectory(clone.Combine(folder.Split('/')));
            File.WriteAllText(clone.Combine([.. folder.Split('/'), "Kunde.cs"]), "class Kunde {}");
        }

        File.WriteAllText(clone.Combine("src", "Other.cs"), "class KundenListe {}"); // the word only as part of another

        var scan = CodeScan.Read(clone.Path, ["Kunde"], TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine("src", "Kunde.cs")], scan.Files.Select(f => f.Relative));
    }

    /// <summary>Review WP-41, K8: every ANSI file of the clone was named, also those that have nothing to do with the entity.</summary>
    [Fact]
    public void A_file_that_is_no_utf8_is_named_only_if_it_holds_a_wanted_word()
    {
        using var clone = new TestFolder();
        File.WriteAllBytes(clone.Combine("Kunde.cs"), [.. "class Kunde { } // Gr"u8, 0xF6, 0xDF, 0x65]); // "Größe" in Windows-1252
        File.WriteAllBytes(clone.Combine("Other.cs"), [.. "class Other { } // Gr"u8, 0xF6, 0xDF, 0x65]);
        File.WriteAllBytes(clone.Combine("End.cs"), [.. "// f"u8, 0xFC, .. "r Kunde"u8]); // the word at the very end (random breaks of R34)

        var scan = CodeScan.Read(clone.Path, ["Kunde"], TestContext.Current.CancellationToken);

        Assert.Equal(["End.cs", "Kunde.cs"], scan.Unreadable.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GW-7: a file open without sharing was skipped without a word, and where the class was not
    /// found, the file that was not read – and may hold it – was not named.
    /// </summary>
    [Fact]
    public async Task A_file_that_could_not_be_read_is_named_also_where_the_class_or_context_is_not_found()
    {
        var mapping = await CodeGenerationModel.MappingAsync();
        using var clone = new TestFolder();
        File.WriteAllBytes(clone.Combine("Kunde.cs"), [.. "class Kunde { } // Gr"u8, 0xF6, 0xDF, 0x65]);
        File.WriteAllText(clone.Combine("Locked.cs"), "class Ctx { }");
        CodeScan scan;
        using (new FileStream(clone.Combine("Locked.cs"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            scan = CodeScan.Read(clone.Path, ["Kunde", "Ctx"], TestContext.Current.CancellationToken);
        }

        string[] notes = [.. scan.Unreadable.Select(f => $"{f} wurde nicht gelesen (größer als 2 MB, weder UTF-8 noch UTF-16 oder in einem anderen Programm geöffnet).")];
        var change = EntityCodeChanges.Plan(mapping, CodeGenerationModel.Kunden.Table.Ref, [], scan);
        var created = NewEntityCode.Plan(mapping, CodeGenerationModel.Termine, [], "Neu", scan);

        Assert.Equal(["Kunde.cs", "Locked.cs"], scan.Unreadable); // also under Linux: .NET's own locks count between .NET programs
        Assert.Equal(notes, change.Notes);
        Assert.Equal(notes, created.Notes.Intersect(notes));
        Assert.False(change.CanWrite || created.CanWrite);
    }

    /// <summary>
    /// GW-11: EF's scaffolding writes partial classes, so an old copy in another project – or another clone of the repository below
    /// this one – counted as one more part and was changed too. A submodule belongs to the clone, also where the work clone is a
    /// worktree (code review of R22, finding 4; the path as git writes it).
    /// </summary>
    [Fact]
    public void A_partial_class_of_another_project_is_ambiguous_and_a_clone_below_the_work_clone_is_not_read()
    {
        using var clone = new TestFolder();
        void Write(string relative, string text)
        {
            var path = clone.Combine(relative.Split('/'));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        const string kunde = "namespace Shop;\npublic partial class Kunde { }\n";
        Write("App/App.csproj", "<Project />");
        Write("App/Kunde.cs", kunde);
        Write("App/Entities/Kunde.Part.cs", kunde);
        Write("worktree/.git", "gitdir: C:/repos/shop/.git/worktrees/x");
        Write("worktree/App/Kunde.cs", kunde);
        Write("clone/.git/HEAD", "ref: refs/heads/main");
        Write("clone/Kunde.cs", kunde);
        Write("module/.git", "gitdir: ../.git/modules/module");
        Write("module/Kunde.cs", kunde.Replace("Kunde", "KundeView", StringComparison.Ordinal));
        Write("sub/.git", "gitdir: ../../main/.git/worktrees/wt/modules/sub\n");
        Write("sub/Kunde.cs", kunde.Replace("Kunde", "KundeView", StringComparison.Ordinal));

        var scan = CodeScan.Read(clone.Path, ["Kunde", "KundeView"], TestContext.Current.CancellationToken);
        Write("Old/Old.csproj", "<Project />");
        Write("Old/Kunde.cs", kunde);
        var withCopy = CodeScan.Read(clone.Path, ["Kunde"], TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine("App", "Kunde.cs"), Path.Combine("App", "Entities", "Kunde.Part.cs"), Path.Combine("module", "Kunde.cs"), Path.Combine("sub", "Kunde.cs")], scan.Files.Select(f => f.Relative));
        Assert.Null(scan.Ambiguous(scan.TypesNamed("Shop.Kunde")));
        Assert.StartsWith("Shop.Kunde ist in mehreren Projekten des Arbeits-Klons deklariert (", withCopy.Ambiguous(withCopy.TypesNamed("Shop.Kunde")), StringComparison.Ordinal);
        Assert.Equal(["clone", "worktree"], scan.OtherClones.Order(StringComparer.Ordinal));
    }
}
