using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Tests.ClrModel.UsageSamples;

namespace FerretSharp.Core.Tests.ClrModel.Usage;

/// <summary>The index over this test assembly's samples with a model export as the model host would write it.</summary>
public sealed class CodeUsageIndexTests
{
    private const string Samples = "FerretSharp.Core.Tests.ClrModel.UsageSamples.";

    private static readonly Lazy<AssemblyUses> Scanned = new(() => IlUsageScanner.Scan(typeof(Customer).Assembly.Location, [], CancellationToken.None));

    internal static PropertyExport Property(string name, string? column, bool shadow = false) =>
        new(name, "string", true, shadow, column, null, null, null, false, null);

    internal static ModelExport Model()
    {
        EntityExport Entity(string name, string table, IReadOnlyList<PropertyExport> properties, IReadOnlyList<ForeignKeyExport>? keys = null, string? dbSet = null) =>
            new(name, Samples + name, false, null, table, "SHOP", null, null, properties, ["Id"], keys ?? [], dbSet);

        return new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", Samples + "ShopContext", "options", null,
        [
            Entity("Customer", "CUSTOMERS",
            [
                Property("Id", "ID"), Property("CreatedAt", "CREATED_AT"), Property("Name", "NAME"), Property("Email", "EMAIL"),
                Property("Unused", "UNUSED"), Property("Version", "VERSION", shadow: true),
            ], dbSet: "Customers"),
            Entity("Order", "ORDERS",
            [
                Property("Id", "ID"), Property("CreatedAt", "CREATED_AT"), Property("CustomerId", "CUSTOMER_ID"), Property("Total", "TOTAL"),
            ], [new ForeignKeyExport(["CustomerId"], "Customer", ["Id"], "Customer", "Orders", false)]),
        ]);
    }

    private static CodeUsageIndex Index(bool asTest = false)
    {
        var uses = Scanned.Value;
        return CodeUsageIndex.Build(Model(), [uses with { IsTest = asTest }]);
    }

    private static EntityExport Entity(CodeUsageIndex index, string name) => index.Model.Entities.Single(e => e.Name == name);

    [Fact]
    public void A_property_has_its_reads_writes_and_expressions_application_code_first()
    {
        var index = Index();

        var uses = index.ForProperty(Entity(index, "Customer"), "Email");

        // The configuration comes first in the file, but mapping code goes after the application's uses.
        Assert.Equal(["ReadEmail", "WriteEmail", "WithEmail", "Configure"], uses.Select(u => u.Use.CallerMethod).ToList());
        Assert.True(uses[^1].IsMapping);
        Assert.All(uses.Take(3), u => Assert.False(u.IsMapping));
    }

    [Fact]
    public void Uses_through_a_base_class_or_interface_count_for_every_entity_with_the_property()
    {
        var index = Index();

        var id = Assert.Single(index.ForProperty(Entity(index, "Order"), "Id"));
        var name = Assert.Single(index.ForProperty(Entity(index, "Customer"), "Name"), u => u.Use.CallerMethod == "Named");

        Assert.Equal(Samples + "EntityBase", id.Via);
        Assert.Equal(Samples + "IHasName", name.Via);
        Assert.Equal(Samples + "EntityBase", Assert.Single(index.ForProperty(Entity(index, "Customer"), "Id")).Via);
    }

    [Fact]
    public void Configuration_on_model_creating_and_dbset_properties_are_mapping()
    {
        var index = Index();

        Assert.True(Assert.Single(index.ForProperty(Entity(index, "Order"), "Total")).IsMapping);
        var queries = index.ForEntity(Entity(index, "Customer"));
        Assert.True(Assert.Single(queries).IsMapping); // Set<Customer>() inside the DbSet property
        Assert.False(Assert.Single(index.ForEntity(Entity(index, "Order"))).IsMapping);
    }

    [Fact]
    public void Unused_leaves_out_mapping_shadow_properties_and_counts_a_foreign_key_through_its_navigation()
    {
        var index = Index();
        var customer = Entity(index, "Customer");
        var order = Entity(index, "Order");

        // Id is the primary key of both (and Customer.Id the principal key of Order.CustomerId): never unused.
        Assert.Equal(["Customer.CreatedAt", "Customer.Unused", "Order.CreatedAt", "Order.Total"],
            index.Unused().Select(u => u.Entity.Name + "." + u.Property.Name).Order().ToList());
        Assert.False(index.IsUnused(customer, customer.Properties.Single(p => p.Name == "Version")));
        // CustomerId is read in Local(); without that, Customer.Orders (the inverse navigation, read in CountOrdersAsync) counts.
        Assert.False(index.IsUnused(order, order.Properties.Single(p => p.Name == "CustomerId")));
    }

    [Fact]
    public void A_foreign_key_read_only_through_its_inverse_navigation_is_used()
    {
        var scanned = Scanned.Value;
        var withoutKey = scanned with { IsTest = false, Uses = scanned.Uses.Where(u => u.Member != "CustomerId").ToList() };
        var index = CodeUsageIndex.Build(Model(), [withoutKey]);
        var order = Entity(index, "Order");

        Assert.Empty(index.ForProperty(order, "CustomerId"));
        Assert.Equal("Customer.Orders", Assert.Single(index.ForColumn(order, "CustomerId")).Navigation);
        Assert.False(index.IsUnused(order, order.Properties.Single(p => p.Name == "CustomerId")));
    }

    [Fact]
    public void A_foreign_key_column_lists_its_own_uses_and_those_of_its_navigations()
    {
        var index = Index();
        var order = Entity(index, "Order");

        var uses = index.ForColumn(order, "CustomerId");

        // Local() reads CustomerId itself, CountOrdersAsync the inverse navigation Customer.Orders.
        Assert.Equal([("Local", null), ("CountOrdersAsync", "Customer.Orders")],
            uses.Select(u => (u.Use.CallerMethod, u.Navigation)).OrderBy(u => u.Navigation).ToList());
        Assert.All(index.ForColumn(order, "Total"), u => Assert.Null(u.Navigation));
    }

    [Fact]
    public void A_shadow_foreign_key_is_used_through_its_navigation_alone()
    {
        var navigation = new CodeUse(Samples + "Order", "Customer", CodeUseKind.Read, "Shop.Billing", "Print", "Billing.cs", 7);
        var model = Model();
        var shadow = model with
        {
            Entities = model.Entities.Select(e => e.Name != "Order" ? e : e with
            {
                Properties = e.Properties.Select(p => p.Name == "CustomerId" ? p with { IsShadow = true } : p).ToList(),
            }).ToList(),
        };
        var index = CodeUsageIndex.Build(shadow, [Scanned.Value with { IsTest = false, Uses = [navigation] }]);

        var use = Assert.Single(index.ForColumn(Entity(index, "Order"), "CustomerId"));

        Assert.Equal(("Print", "Order.Customer"), (use.Use.CallerMethod, use.Navigation));
    }

    [Fact]
    public void Navigations_to_an_entity_load_its_rows_from_either_side()
    {
        var navigation = new CodeUse(Samples + "Order", "Customer", CodeUseKind.Expression, "Shop.Billing", "WithCustomer", "Billing.cs", 9);
        var scanned = Scanned.Value;
        var index = CodeUsageIndex.Build(Model(), [scanned with { IsTest = false, Uses = [.. scanned.Uses, navigation] }]);

        // Include(o => o.Customer) loads customers, customer.Orders loads orders; neither names the other's set.
        Assert.Equal(["Order.Customer"], index.NavigationsTo(Entity(index, "Customer")).Select(u => u.Navigation));
        Assert.Equal(["CountOrdersAsync"], index.NavigationsTo(Entity(index, "Order")).Select(u => u.Use.CallerMethod));
        Assert.All(index.ForEntity(Entity(index, "Customer")), u => Assert.Null(u.Navigation));
    }

    /// <summary>The export gives a derived type the foreign keys of its base: one place in the code stays one, named as the code has it.</summary>
    [Fact]
    public void A_navigation_of_a_base_class_is_listed_once()
    {
        EntityExport Vehicle(string name, string? baseType) => new(name, "Shop." + name, false, baseType, "FAHRZEUG", null, null, null, [Property("HalterId", "HALTER_ID")], [],
            [new ForeignKeyExport(["HalterId"], "Halter", ["Id"], "Halter", null, false)]);
        var owner = new EntityExport("Halter", "Shop.Halter", false, null, "HALTER", null, null, null, [Property("Id", "ID")], ["Id"], []);
        var index = CodeUsageIndex.Build(Model() with { Entities = [Vehicle("Auto", "Fahrzeug"), Vehicle("Fahrzeug", null), owner] },
        [
            Scanned.Value with
            {
                IsTest = false,
                Types = [new TypeLink("Shop.Fahrzeug", null, [], ["HalterId", "Halter"], []), new TypeLink("Shop.Auto", "Shop.Fahrzeug", [], [], [])],
                Uses = [new CodeUse("Shop.Fahrzeug", "Halter", CodeUseKind.Read, "Shop.Brief", "Print", "Brief.cs", 3)],
            },
        ]);

        Assert.Equal(["Fahrzeug.Halter"], index.NavigationsTo(owner).Select(u => u.Navigation));
    }

    /// <summary>Deep review 3.84.0 clr-model, MD16: a many-to-many navigation loads its target and the rows of the join table.</summary>
    [Fact]
    public void A_many_to_many_navigation_leads_to_the_target_and_the_join_table()
    {
        EntityExport Entity(string name, params string[] properties) =>
            new(name, "Shop." + name, false, null, name.ToUpperInvariant(), null, null, null, [.. properties.Select(p => Property(p, p.ToUpperInvariant()))], [], []);
        var article = Entity("Article", "Id") with { SkipNavigations = [new SkipNavigationExport("Tags", "Tag", "ArticleTag")] };
        var join = Entity("ArticleTag", "ArticleId") with { ForeignKeys = [new ForeignKeyExport(["ArticleId"], "Article", ["Id"], null, null, false)] };
        var tag = Entity("Tag", "Id");
        var use = new CodeUse("Shop.Article", "Tags", CodeUseKind.Expression, "Shop.Catalog", "WithTags", "Catalog.cs", 4);
        var index = CodeUsageIndex.Build(Model() with { Entities = [article, join, tag] }, [Scanned.Value with { IsTest = false, Uses = [use] }]);

        Assert.Equal([["Article.Tags"], ["Article.Tags"], []], new[] { tag, join, article }.Select(e => index.NavigationsTo(e).Select(u => u.Navigation)));
        Assert.Equal("Article.Tags", Assert.Single(index.ForColumn(join, "ArticleId")).Navigation);
    }

    [Fact]
    public void Keys_are_never_unused()
    {
        var scanned = Scanned.Value;
        var index = CodeUsageIndex.Build(Model(), [scanned with { IsTest = false, Uses = [] }]);
        var customer = Entity(index, "Customer");

        Assert.False(index.IsUnused(customer, customer.Properties.Single(p => p.Name == "Id")));
        Assert.True(index.IsUnused(customer, customer.Properties.Single(p => p.Name == "Email")));
        Assert.DoesNotContain(index.Unused(), u => u.Property.Name == "Id");

        // An alternate key: the foreign key of another entity points to it, so EF joins and saves with it.
        var model = Model();
        var toName = model with { Entities = [model.Entities[0], model.Entities[1] with { ForeignKeys = [new ForeignKeyExport(["CustomerId"], "Customer", ["Name"], null, null, false)] }] };
        Assert.False(Unused(CodeUsageIndex.Build(toName, [scanned with { IsTest = false, Uses = [] }]), toName.Entities[0], "Name"));
    }

    /// <summary>The entities of the second half of the samples, with the context the project links.</summary>
    private static (CodeUsageIndex Index, EntityExport Parcel, EntityExport Shipment, EntityExport Stop) Parcels()
    {
        EntityExport Entity(string name, params string[] properties) =>
            new(name, Samples + name, false, null, name.ToUpperInvariant(), null, null, null, [.. properties.Select(p => Property(p, p.ToUpperInvariant()))], [], [],
                name == "Parcel" ? "Parcels" : null);

        var (parcel, shipment, stop) = (Entity("Parcel", "Carrier", "Route", "Tenant"), Entity("Shipment", "Code"), Entity("Stop", "Number", "Place"));
        var model = new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", Samples + "ParcelContext", "options", null, [parcel, shipment, stop]);
        return (CodeUsageIndex.Build(model, [Scanned.Value with { IsTest = false }]), parcel, shipment, stop);
    }

    private static bool Unused(CodeUsageIndex index, EntityExport entity, string property) =>
        index.IsUnused(entity, entity.Properties.Single(p => p.Name == property));

    /// <summary>Deep review 3.84.0 clr-model, MD6: a service that gets the context as an interface queried nothing.</summary>
    [Fact]
    public void Queries_through_an_interface_of_the_context_are_queries_of_the_table()
    {
        var (index, parcel, _, _) = Parcels();

        Assert.Equal([("All", false), ("Rest", false), ("get_Parcels", true)],
            index.ForEntity(parcel).Select(u => (u.Use.CallerMethod, u.IsMapping)).OrderBy(u => u.CallerMethod, StringComparer.Ordinal));
        Assert.Equal(Samples + "IParcelContext", index.ForEntity(parcel).Single(u => u.Use.CallerMethod == "All").Via);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD3 (1, 4) and MD18: a query property of the context uses the columns it filters by, a
    /// query filter those of every query; an extension method on the ModelBuilder only maps them.
    /// </summary>
    [Fact]
    public void A_query_of_the_context_uses_a_column_and_a_mapping_method_elsewhere_does_not()
    {
        var (index, parcel, _, _) = Parcels();

        Assert.False(Unused(index, parcel, "Carrier"));
        Assert.False(Unused(index, parcel, "Tenant"));
        Assert.All(index.ForProperty(parcel, "Route"), u => Assert.True(u.IsMapping));
        Assert.Equal(["MapParcels", "OnModelCreating"], index.ForProperty(parcel, "Route").Select(u => u.Use.CallerMethod).Order());
        Assert.True(Unused(index, parcel, "Route"));
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD17: PrintMembers of a record reads every property, and nobody wrote it. A positional
    /// record keeps the reads of its Deconstruct: its constructor writes the fields, which the scan does not see.
    /// </summary>
    [Fact]
    public void What_the_compiler_adds_to_a_record_is_no_use_but_its_deconstruction_is()
    {
        var (index, _, shipment, stop) = Parcels();

        Assert.Empty(index.ForProperty(shipment, "Code"));
        Assert.True(Unused(index, shipment, "Code"));
        Assert.Equal(["Deconstruct"], index.ForProperty(stop, "Place").Select(u => u.Use.CallerMethod));
        Assert.False(Unused(index, stop, "Place"));
    }

    private const string Audited = "Common.EntityBase";

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD3 and MD4: "unused" only where every use would have been seen. The base class
    /// <c>Common.EntityBase</c> and the interface <c>Common.IHasName</c> are of a package: calls through them are not kept.
    /// </summary>
    [Theory]
    [InlineData("Email", CodeUseState.Unused)]
    [InlineData("ChangedAt", CodeUseState.TypeNotRead)] // declared in the base class of the package
    [InlineData("Name", CodeUseState.TypeNotRead)] // implements the interface of the package
    [InlineData("FirmaId", CodeUseState.TypeNotRead)] // Firma.Kunden joins over it, and the code of Firma was not read
    [InlineData("_rating", CodeUseState.TypeNotRead)] // a field, or declared in the base class: not known which
    [InlineData("RowVersion", CodeUseState.Used)] // EF reads it with every save
    public void A_property_is_unused_only_if_all_code_reaching_it_was_read(string property, CodeUseState expected)
    {
        var kunde = new EntityExport("Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Property("Email", "EMAIL"), Property("ChangedAt", "CHANGED_AT"), Property("Name", "NAME"), Property("_rating", "RATING"), Property("RowVersion", "V") with { NeededByEf = true }, Property("FirmaId", "FIRMA_ID")],
            [], [new ForeignKeyExport(["FirmaId"], "Firma", ["Id"], null, "Kunden", false)]);
        var firma = new EntityExport("Firma", "Common.Firma", false, null, "FIRMA", null, null, null, [Property("Id", "ID")], ["Id"], []);
        var model = Model() with { Entities = [kunde, firma] };
        var assembly = Scanned.Value with
        {
            IsTest = false,
            Types = [new TypeLink("Shop.Kunde", Audited, ["Common.IHasName"], ["Email", "Name", "RowVersion", "FirmaId"], ["Name"])],
            Uses = [],
        };

        Assert.Equal(expected, CodeUsageIndex.Build(model, [assembly]).StateOf(kunde, kunde.Properties.Single(p => p.Name == property)));
    }

    /// <summary>MD3 (3): mapped to a field (<c>builder.Property("_email")</c>) – the type was read and has no such property.</summary>
    [Fact]
    public void A_property_without_a_getter_is_not_called_unused()
    {
        var index = Index();

        Assert.Equal(CodeUseState.NoGetter, index.StateOf(Entity(index, "Customer"), Property("_email", "EMAIL_RAW")));
        Assert.Equal(CodeUseState.NoGetter, index.StateOf(Entity(index, "Customer"), Property("Version", "VERSION", shadow: true)));
    }

    [Fact]
    public void Uses_in_a_test_assembly_are_shown_but_do_not_count()
    {
        var index = Index(asTest: true);
        var customer = Entity(index, "Customer");

        Assert.All(index.ForProperty(customer, "Email"), u => Assert.True(u.IsTest));
        Assert.True(index.IsUnused(customer, customer.Properties.Single(p => p.Name == "Email")));
    }
}
