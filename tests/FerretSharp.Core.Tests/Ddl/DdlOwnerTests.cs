using FerretSharp.Core.Audit;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Ddl;

public class DdlOwnerTests
{
    [Fact]
    public void Table_index_and_foreign_key_into_the_own_schema_lose_the_owner()
    {
        const string ddl = """
            CREATE TABLE "SHOP"."ORDERS"
               (	"ID" NUMBER(10,0) NOT NULL ENABLE,
            	"CUSTOMER_ID" NUMBER(10,0),
            	 CONSTRAINT "ORDERS_PK" PRIMARY KEY ("ID")
              USING INDEX PCTFREE 10 INITRANS 2 TABLESPACE "USERS"  ENABLE,
            	 CONSTRAINT "ORDERS_CUSTOMER_FK" FOREIGN KEY ("CUSTOMER_ID")
            	  REFERENCES "SHOP"."CUSTOMER" ("ID") ENABLE
               ) SEGMENT CREATION IMMEDIATE
              TABLESPACE "USERS"
            """;

        Assert.Equal("""
            CREATE TABLE "ORDERS"
               (	"ID" NUMBER(10,0) NOT NULL ENABLE,
            	"CUSTOMER_ID" NUMBER(10,0),
            	 CONSTRAINT "ORDERS_PK" PRIMARY KEY ("ID")
              USING INDEX PCTFREE 10 INITRANS 2 TABLESPACE "USERS"  ENABLE,
            	 CONSTRAINT "ORDERS_CUSTOMER_FK" FOREIGN KEY ("CUSTOMER_ID")
            	  REFERENCES "CUSTOMER" ("ID") ENABLE
               ) SEGMENT CREATION IMMEDIATE
              TABLESPACE "USERS"
            """, DdlOwner.Omit(ddl, "SHOP"));
    }

    // Other schemas, the owner in another case, a column called like the owner, nothing to omit, the owner's name as the
    // object of another schema.
    [Theory]
    [InlineData("""CONSTRAINT "FK" FOREIGN KEY ("COUNTRY") REFERENCES "MASTER"."COUNTRY" ("CODE") ENABLE""")]
    [InlineData("""CREATE TABLE "shop"."T" ("A" NUMBER)""")]
    [InlineData("""CREATE TABLE "T" ("SHOP" VARCHAR2(10), CHECK ("SHOP" IS NOT NULL))""")]
    [InlineData("")]
    [InlineData("""DEFAULT "OTHER"."SHOP"."NEXTVAL" """)]
    [InlineData("""DEFAULT "OTHER". /* c */ "SHOP"."NEXTVAL" """)]
    public void Only_the_quoted_owner_before_a_dot_goes(string ddl)
    {
        Assert.Equal(ddl, DdlOwner.Omit(ddl, "SHOP"));
    }

    [Fact]
    public void Only_the_first_part_of_a_dotted_name_is_the_owner()
    {
        // A sequence or function named like its schema (Review): only the schema goes.
        Assert.Equal("""
            CREATE TABLE "T" ("ID" NUMBER DEFAULT "SHOP"."NEXTVAL", "V" AS ("SHOP"."F"("ID")))
            """, DdlOwner.Omit("""
            CREATE TABLE "SHOP"."T" ("ID" NUMBER DEFAULT "SHOP"."SHOP"."NEXTVAL", "V" AS ("SHOP"."SHOP"."F"("ID")))
            """, "SHOP"));
    }

    [Fact]
    public void Literals_and_comments_stay()
    {
        const string ddl = """
            CREATE TABLE "SHOP"."T" ("NOTE" VARCHAR2(30) DEFAULT '"SHOP".x' -- "SHOP".y
            , "Q" VARCHAR2(30) DEFAULT q'["SHOP".z]' /* "SHOP".w */)
            """;

        Assert.Equal("""
            CREATE TABLE "T" ("NOTE" VARCHAR2(30) DEFAULT '"SHOP".x' -- "SHOP".y
            , "Q" VARCHAR2(30) DEFAULT q'["SHOP".z]' /* "SHOP".w */)
            """, DdlOwner.Omit(ddl, "SHOP"));
    }

    [Fact]
    public void View_and_trigger_source_keeps_unquoted_names()
    {
        const string view = """
            CREATE OR REPLACE FORCE EDITIONABLE VIEW "SHOP"."V" ("ID") AS
              SELECT SHOP.ID FROM SHOP.ORDERS SHOP
            """;
        const string trigger = """
            CREATE OR REPLACE EDITIONABLE TRIGGER "SHOP"."ORDERS_BI" BEFORE INSERT ON "SHOP"."ORDERS" FOR EACH ROW
            BEGIN
              :NEW.ID := SHOP.ORDERS_SEQ.NEXTVAL;
            END;
            /
            ALTER TRIGGER "SHOP"."ORDERS_BI" ENABLE
            """;

        Assert.Equal("""
            CREATE OR REPLACE FORCE EDITIONABLE VIEW "V" ("ID") AS
              SELECT SHOP.ID FROM SHOP.ORDERS SHOP
            """, DdlOwner.Omit(view, "SHOP"));
        Assert.Equal("""
            CREATE OR REPLACE EDITIONABLE TRIGGER "ORDERS_BI" BEFORE INSERT ON "ORDERS" FOR EACH ROW
            BEGIN
              :NEW.ID := SHOP.ORDERS_SEQ.NEXTVAL;
            END;
            /
            ALTER TRIGGER "ORDERS_BI" ENABLE
            """, DdlOwner.Omit(trigger, "SHOP"));
    }

    [Fact]
    public void The_designers_script_of_a_new_table_runs_in_any_schema()
    {
        // The table designer's script (small-designer-script-without-owner): every statement OracleDdl writes names the
        // table, its keys, index and comments quoted with the owner – all of them go, the script needs no edit.
        var ort = new NewTable("SHOP", "ORT", "Orte");
        var draft = new TableDraft(
        [
            new ColumnDraft(null, new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)),
            new ColumnDraft(null, new ColumnInfo("PARENT_ID", "NUMBER", null, false, 10, 0, true, false, null, 2, "Übergeordneter Ort")),
        ])
        {
            AddedConstraints =
            [
                new ConstraintDraft("PK_ORT", ConstraintType.PrimaryKey, ["ID"]),
                new ConstraintDraft("FK_ORT_PARENT", ConstraintType.ForeignKey, ["PARENT_ID"], References: ort.Ref, ReferencedColumns: ["ID"]),
            ],
        };
        var plan = TableDesign.PlanNew(ort, draft, new Dictionary<TableRef, TableDetails>(), []);
        Assert.Empty(plan.Problems);

        var script = DdlOwner.Omit(DdlScript.Render(plan.Steps), "SHOP");

        Assert.Equal("""
            CREATE TABLE "ORT" (
                "ID" NUMBER(10) NOT NULL,
                "PARENT_ID" NUMBER(10));

            ALTER TABLE "ORT" ADD CONSTRAINT "PK_ORT" PRIMARY KEY ("ID");

            ALTER TABLE "ORT" ADD CONSTRAINT "FK_ORT_PARENT" FOREIGN KEY ("PARENT_ID") REFERENCES "ORT" ("ID");

            CREATE INDEX "IX_ORT_PARENT_ID" ON "ORT" ("PARENT_ID");

            COMMENT ON TABLE "ORT" IS 'Orte';

            COMMENT ON COLUMN "ORT"."PARENT_ID" IS 'Übergeordneter Ort';
            """.ReplaceLineEndings("\n"), script);
        Assert.False(DdlOwner.RemainsUnquoted(script, "SHOP"));
    }

    [Fact]
    public void An_audit_trigger_keeps_its_unquoted_owner_and_says_so()
    {
        // The audit template writes {table}, {trigger} and {audit_table} as identifiers with their owner (SHOP.KUNDE):
        // Omit leaves them – they may as well be an alias in source – and the designer's script warns instead.
        var trigger = AuditTemplates.Default.TriggerFor(new TableRef("SHOP", "KUNDE"),
            [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)]);

        var script = DdlOwner.Omit(trigger.Sql, "SHOP");

        Assert.Contains("SHOP.KUNDE", script, StringComparison.Ordinal);
        Assert.True(DdlOwner.RemainsUnquoted(script, "SHOP"));
    }

    // Unquoted as the first part of a name, also in lower case and with spaces or a comment before the dot.
    [Theory]
    [InlineData("CREATE TRIGGER SHOP.T AFTER INSERT ON X FOR EACH ROW BEGIN NULL; END;")]
    [InlineData("INSERT INTO shop.AUDIT_KUNDE (ID) VALUES (1)")]
    [InlineData("SELECT 1 FROM SHOP /* c */ . X")]
    public void An_unquoted_owner_before_a_name_remains(string ddl)
    {
        Assert.True(DdlOwner.RemainsUnquoted(ddl, "SHOP"));
    }

    // Quoted (Omit's part), in a literal or comment, as the second part of a name, without a dot, an owner Oracle never reads
    // unquoted, nothing at all.
    [Theory]
    [InlineData("""ALTER TABLE "SHOP"."T" ADD ("A" NUMBER)""", "SHOP")]
    [InlineData("COMMENT ON TABLE T IS 'SHOP.T' -- SHOP.T", "SHOP")]
    [InlineData("""DEFAULT OTHER.SHOP.NEXTVAL""", "SHOP")]
    [InlineData("""CREATE TABLE T ("SHOP" NUMBER, SHOP NUMBER)""", "SHOP")]
    [InlineData("CREATE TRIGGER Shop.T AFTER INSERT ON X FOR EACH ROW BEGIN NULL; END;", "Shop")]
    [InlineData("", "SHOP")]
    public void Nothing_else_remains(string ddl, string owner)
    {
        Assert.False(DdlOwner.RemainsUnquoted(ddl, owner));
    }

    [Fact]
    public void Grants_lose_the_owner_but_keep_the_grantee()
    {
        var grants = GrantDdl.Script(new TableRef("SHOP", "ORDERS"),
            [new ObjectGrant("SHOP", "SELECT", [], "SHOP", false, false)]);

        Assert.Equal("""GRANT SELECT ON "ORDERS" TO "SHOP" """.TrimEnd(), DdlOwner.Omit(Assert.Single(grants), "SHOP"));
    }
}
