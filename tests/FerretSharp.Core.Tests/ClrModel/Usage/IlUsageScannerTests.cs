using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Tests.ClrModel.UsageSamples;

namespace FerretSharp.Core.Tests.ClrModel.Usage;

/// <summary>The IL scanner against this test assembly (<c>UsageSamples.cs</c>): real compiler output with a portable PDB.</summary>
public sealed class IlUsageScannerTests
{
    private const string Samples = "FerretSharp.Core.Tests.ClrModel.UsageSamples.";

    private static readonly Lazy<AssemblyUses> Scanned = new(() => IlUsageScanner.Scan(typeof(Customer).Assembly.Location, [], CancellationToken.None));

    private static AssemblyUses Uses => Scanned.Value;

    /// <summary>The line of the marker comment in the samples' source (the PDB names the file as it was built).</summary>
    private static int LineOf(string marker)
    {
        var document = Uses.Uses.First(u => u.Document?.EndsWith("UsageSamples.cs", StringComparison.OrdinalIgnoreCase) == true).Document!;
        var lines = File.ReadAllLines(document);
        return Array.FindIndex(lines, l => l.Contains("// marker: " + marker, StringComparison.Ordinal)) + 1;
    }

    private static CodeUse Single(string type, string member, CodeUseKind kind, string callerMethod) =>
        Assert.Single(Uses.Uses, u => u.Type == Samples + type && u.Member == member && u.Kind == kind && u.CallerMethod == callerMethod);

    [Fact]
    public void A_getter_call_is_a_read_with_file_and_line()
    {
        var use = Single("Customer", "Email", CodeUseKind.Read, "ReadEmail");

        Assert.Equal(Samples + "CustomerService", use.CallerType);
        Assert.EndsWith("UsageSamples.cs", use.Document);
        Assert.Equal(LineOf("read-email"), use.Line);
        Assert.True(Uses.HasPdb);
        Assert.True(Uses.IsTest);
    }

    [Fact]
    public void Setters_and_object_initializers_are_writes()
    {
        Assert.Equal(LineOf("write-email"), Single("Customer", "Email", CodeUseKind.Write, "WriteEmail").Line);
        Assert.Equal(LineOf("init-name"), Single("Customer", "Name", CodeUseKind.Write, "Create").Line);
    }

    [Fact]
    public void An_expression_tree_names_the_getter_and_counts_for_the_method_it_is_written_in()
    {
        var use = Single("Customer", "Email", CodeUseKind.Filter, "WithEmail");

        Assert.Equal(Samples + "CustomerService", use.CallerType);
        Assert.Equal(LineOf("linq-email"), use.Line);
    }

    [Fact]
    public void The_property_an_execute_update_sets_is_a_write_and_its_value_a_read()
    {
        var line = LineOf("execute-update");

        Assert.Equal(line, Single("Invoice", "Number", CodeUseKind.Write, "Rename").Line);
        Assert.Equal(line, Single("Invoice", "Note", CodeUseKind.Write, "Rename").Line);
        // The value i => i.Number + i.Note reads both.
        Assert.Equal(line, Single("Invoice", "Number", CodeUseKind.Expression, "Rename").Line);
        Assert.Equal(line, Single("Invoice", "Note", CodeUseKind.Expression, "Rename").Line);
        Assert.Equal(LineOf("execute-update-amount"), Single("Invoice", "Amount", CodeUseKind.Write, "Raise").Line);
        Assert.Equal(LineOf("execute-update-amount"), Single("Invoice", "Amount", CodeUseKind.Expression, "Raise").Line);
    }

    [Fact]
    public void The_condition_of_where_any_and_first_is_a_filter_other_lambdas_are_not()
    {
        var line = LineOf("filter-where");

        Assert.Equal(line, Single("Ticket", "Status", CodeUseKind.Filter, "OpenTitles").Line);
        Assert.Equal(line, Single("Ticket", "Due", CodeUseKind.Expression, "OpenTitles").Line);
        Assert.Equal(line, Single("Ticket", "Title", CodeUseKind.Expression, "OpenTitles").Line);
        // EF's async operator, with a call for the token between the tree and the operator.
        Assert.Equal(LineOf("filter-async"), Single("Ticket", "Number", CodeUseKind.Filter, "ByNumberAsync").Line);
        // A nested lambda belongs to the condition of the outer operator.
        Single("Ticket", "Notes", CodeUseKind.Filter, "WithNote");
        Single("TicketNote", "Text", CodeUseKind.Filter, "WithNote");
    }

    [Fact]
    public void A_tree_returned_or_passed_to_own_code_is_no_filter_its_use_is_not_known()
    {
        Assert.Equal(LineOf("filter-returned"), Single("Ticket", "Owner", CodeUseKind.Expression, "Mine").Line);
        Assert.Equal(LineOf("filter-own-method"), Single("Ticket", "Owner", CodeUseKind.Expression, "Unowned").Line);
        Assert.DoesNotContain(Uses.Uses, u => u.Type == Samples + "Ticket" && u.Kind == CodeUseKind.Filter && u.Member == "Owner");
    }

    [Fact]
    public void A_value_the_condition_compares_with_is_no_filter()
    {
        // t.Number == parent.Number: the row's Number is filtered by, the parent's only gives the value (also from a
        // field of this and along a chain of properties).
        var line = LineOf("filter-values");
        foreach (var member in new[] { "Number", "Due", "Title" })
        {
            Assert.Equal(line, Single("Ticket", member, CodeUseKind.Filter, "Follow").Line);
            Assert.Equal(line, Single("Ticket", member, CodeUseKind.Expression, "Follow").Line);
        }

        Single("TicketNote", "Ticket", CodeUseKind.Expression, "Follow");
        Assert.DoesNotContain(Uses.Uses, u => u is { Member: "Ticket", Kind: CodeUseKind.Filter });
    }

    [Fact]
    public void A_getter_on_the_parameter_after_a_constant_is_a_filter()
    {
        // "open" == t.Status: the constant comes first, the parameter's getter after it is still filtered by. A static
        // property (TicketClock.Current.Due) is a value.
        var line = LineOf("filter-reversed");
        Assert.Equal(line, Single("Ticket", "Status", CodeUseKind.Filter, "Reversed").Line);
        Assert.Equal(line, Single("Ticket", "Title", CodeUseKind.Filter, "Reversed").Line);
        Assert.Equal(line, Single("Ticket", "Due", CodeUseKind.Filter, "Reversed").Line);
        Assert.Equal(line, Single("Ticket", "Due", CodeUseKind.Expression, "Reversed").Line);
        Single("TicketClock", "Current", CodeUseKind.Expression, "Reversed");
    }

    [Fact]
    public void A_tree_put_into_a_collection_is_no_filter()
    {
        Assert.Equal(LineOf("filter-map"), Single("Ticket", "Status", CodeUseKind.Filter, "SortedByMap").Line);
        Single("Ticket", "Title", CodeUseKind.Expression, "SortedByMap");
        Single("Ticket", "Due", CodeUseKind.Expression, "SortedByMap");
        Assert.DoesNotContain(Uses.Uses, u => u is { Kind: CodeUseKind.Filter, CallerMethod: "SortedByMap" } && u.Member != "Status");
        // A constructor right after the lambda creates an argument of its own, it does not take the tree.
        Assert.Equal(LineOf("filter-default"), Single("Ticket", "Status", CodeUseKind.Filter, "OrDefault").Line);
    }

    [Fact]
    public void A_tree_kept_in_a_variable_or_passed_in_a_params_array_is_no_filter()
    {
        Assert.Equal(LineOf("filter-stored"), Single("Ticket", "Status", CodeUseKind.Filter, "Sorted").Line);
        Single("Ticket", "Title", CodeUseKind.Expression, "Sorted");
        Single("Ticket", "Due", CodeUseKind.Expression, "Sorted");
        Single("Ticket", "Number", CodeUseKind.Expression, "Sorted");

        Assert.Equal(LineOf("filter-params"), Single("Ticket", "Status", CodeUseKind.Filter, "Loaded").Line);
        Single("Ticket", "Notes", CodeUseKind.Expression, "Loaded");
        Single("Ticket", "Title", CodeUseKind.Expression, "Loaded");
        Assert.DoesNotContain(Uses.Uses, u => u is { Kind: CodeUseKind.Filter, CallerMethod: "Sorted" or "Loaded" } && u.Member != "Status");
    }

    [Fact]
    public void The_condition_of_all_is_no_filter()
    {
        // NOT EXISTS (… WHERE NOT …): an index on the column seldom helps there.
        Single("Ticket", "Status", CodeUseKind.Expression, "AllClosed");
    }

    [Fact]
    public void Lambdas_async_methods_and_local_functions_resolve_to_the_method_as_written()
    {
        Assert.Equal(LineOf("async-orders"), Single("Customer", "Orders", CodeUseKind.Read, "CountOrdersAsync").Line);
        Assert.Equal(LineOf("lambda-base-id"), Single("EntityBase", "Id", CodeUseKind.Read, "Ids").Line);
        Assert.Equal(LineOf("local-function"), Single("Order", "CustomerId", CodeUseKind.Read, "Local").Line);
        Assert.All(Uses.Uses.Where(u => u.CallerType.StartsWith(Samples, StringComparison.Ordinal)), u => Assert.DoesNotContain('<', u.CallerType));
    }

    [Fact]
    public void A_base_class_interface_or_nested_type_is_named_as_the_il_names_it()
    {
        Single("EntityBase", "Id", CodeUseKind.Read, "Ids");
        Single("IHasName", "Name", CodeUseKind.Read, "Named");
        Assert.Equal(LineOf("nested-quantity"), Single("Order+Line", "Quantity", CodeUseKind.Read, "Quantity").Line);
    }

    [Fact]
    public void Set_of_t_on_a_context_is_a_query_of_the_entity()
    {
        Assert.Equal(LineOf("set-orders"), Single("Order", "", CodeUseKind.Query, "Orders").Line);
        Assert.Equal(LineOf("dbset-customers"), Single("Customer", "", CodeUseKind.Query, "get_Customers").Line);
    }

    [Fact]
    public void Mapping_code_is_recorded_with_its_caller_so_the_index_can_tell_it_apart()
    {
        var configuration = Single("Customer", "Email", CodeUseKind.Expression, "Configure");
        var onModelCreating = Single("Order", "Total", CodeUseKind.Expression, "OnModelCreating");

        Assert.Equal(Samples + "CustomerConfiguration", configuration.CallerType);
        Assert.Equal(LineOf("mapping-configuration"), configuration.Line);
        Assert.Equal(Samples + "ShopContext", onModelCreating.CallerType);
    }

    [Fact]
    public void Framework_members_and_unused_properties_are_not_kept()
    {
        Assert.DoesNotContain(Uses.Uses, u => u.Type == "System.String");
        Assert.DoesNotContain(Uses.Uses, u => u.CallerMethod == "Framework");
        Assert.DoesNotContain(Uses.Uses, u => u.Type == Samples + "Customer" && u.Member == "Unused");
    }

    [Fact]
    public void A_file_a_build_deleted_meanwhile_is_an_io_error_not_a_null_reference()
    {
        var gone = Path.Combine(Path.GetTempPath(), $"ferret-gone-{Guid.NewGuid():N}.dll");

        Assert.Throws<FileNotFoundException>(() => IlUsageScanner.Scan(gone, [], TestContext.Current.CancellationToken));
        Assert.Throws<FileNotFoundException>(() => IlUsageScanner.ReadMvid(gone));
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-6: a <c>switch</c> with a negative count moved the scan backwards, for ever; no
    /// compiler writes one, a damaged or obfuscated assembly may hold it.
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    [InlineData(int.MaxValue)]
    public void A_switch_with_an_impossible_count_is_a_broken_image(int count) =>
        Assert.Throws<BadImageFormatException>(() => IlOpCodes.OperandSize(OperandType.InlineSwitch, [.. BitConverter.GetBytes(count)], 0));

    /// <summary>MG-6: a type reference that is its own scope overflowed the stack, which ends the whole app.</summary>
    [Fact]
    public void A_type_reference_within_itself_is_a_broken_image() =>
        AssertBroken(Derived(metadata => metadata.AddTypeReference(MetadataTokens.TypeReferenceHandle(1), default, metadata.GetOrAddString("Self"))));

    /// <summary>
    /// Code review of R21, 7: the decoder of .NET calls itself for every level of a signature and overflowed the stack, too –
    /// also over several signatures that lead into each other.
    /// </summary>
    [Theory]
    [InlineData(100_000, false)]
    [InlineData(250, true)]
    public void A_signature_nested_too_deep_is_a_broken_image(int levels, bool withinItself) =>
        AssertBroken(Derived(metadata =>
        {
            var signature = new BlobBuilder();
            signature.WriteBytes((byte)SignatureTypeCode.SZArray, levels);
            if (withinItself)
            {
                signature.WriteByte((byte)SignatureTypeCode.OptionalModifier); // the only place the decoder takes a specification
                signature.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(MetadataTokens.TypeSpecificationHandle(1)));
            }

            signature.WriteByte((byte)SignatureTypeCode.Int32);
            return metadata.AddTypeSpecification(metadata.GetOrAddBlob(signature));
        }));

    /// <summary>The levels are read as the decoder reads them: every signature of .NET's core library to its last byte, none near the limit.</summary>
    [Fact]
    public void Signatures_a_compiler_writes_are_read_exactly()
    {
        using var pe = new PEReader(File.OpenRead(typeof(object).Assembly.Location));
        var reader = pe.GetMetadataReader();
        var deepest = 0;
        void Read(BlobHandle signature, bool isType)
        {
            var blob = reader.GetBlobReader(signature);
            deepest = Math.Max(deepest, SignatureNesting.Of(ref blob, isType));
            Assert.Equal(0, blob.RemainingBytes);
        }

        foreach (var method in reader.MethodDefinitions)
        {
            Read(reader.GetMethodDefinition(method).Signature, isType: false);
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.TypeSpec); row++)
        {
            Read(reader.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(row)).Signature, isType: true);
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            Read(reader.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row)).Signature, isType: false);
        }

        Assert.InRange(deepest, 3, 30);
    }

    private static void AssertBroken(byte[] image)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ferret-loop-{Guid.NewGuid():N}.dll");
        File.WriteAllBytes(path, image);
        try
        {
            Assert.Throws<BadImageFormatException>(() => IlUsageScanner.Scan(path, [], TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>An assembly with one type deriving from the type <paramref name="baseType"/> adds.</summary>
    private static byte[] Derived(Func<MetadataBuilder, EntityHandle> baseType)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Loop.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Loop"), new Version(1, 0), default, default, 0, System.Reflection.AssemblyHashAlgorithm.None);
        var parent = baseType(metadata);
        var (field, method) = (MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, field, method);
        metadata.AddTypeDefinition(System.Reflection.TypeAttributes.Public, default, metadata.GetOrAddString("Child"), parent, field, method);
        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
        return image.ToArray();
    }

    [Fact]
    public void A_cancelled_scan_ends() =>
        Assert.ThrowsAny<OperationCanceledException>(() => IlUsageScanner.Scan(typeof(Customer).Assembly.Location, [], new CancellationToken(canceled: true)));

    [Fact]
    public void Types_carry_base_type_and_interfaces_for_inheritance()
    {
        var customer = Assert.Single(Uses.Types, t => t.Type == Samples + "Customer");

        Assert.Equal(Samples + "EntityBase", customer.BaseType);
        Assert.Equal([Samples + "IHasName"], customer.Interfaces);
        Assert.Equal(["Name", "Email", "Unused", "Orders"], customer.Properties);
        Assert.Equal(["Name"], customer.VirtualProperties); // it implements IHasName.Name
        Assert.Equal(["Microsoft.EntityFrameworkCore.IEntityTypeConfiguration`1"],
            Assert.Single(Uses.Types, t => t.Type == Samples + "CustomerConfiguration").Interfaces);
        Assert.DoesNotContain(Uses.Types, t => t.Type.Contains('<'));
    }

    [Fact]
    public void Only_types_of_the_solution_count_and_the_mvid_identifies_the_build()
    {
        var path = typeof(Customer).Assembly.Location;

        Assert.Equal(typeof(Customer).Assembly.ManifestModule.ModuleVersionId, Uses.Mvid);
        Assert.Equal(Uses.Mvid, IlUsageScanner.ReadMvid(path));
        Assert.Equal(["FerretSharp.Core.Tests"], Uses.SolutionAssemblies);
        // Core's own types are another assembly: not kept unless named as part of the solution.
        Assert.DoesNotContain(Uses.Uses, u => u.Type.StartsWith("FerretSharp.Core.ClrModel.", StringComparison.Ordinal));
        Assert.Contains(IlUsageScanner.Scan(path, ["FerretSharp.Core"], TestContext.Current.CancellationToken).Uses, u => u.Type.StartsWith("FerretSharp.Core.", StringComparison.Ordinal) && !u.Type.StartsWith("FerretSharp.Core.Tests", StringComparison.Ordinal));
    }
}
