using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>
/// Code review R11: an exception logged where the connection is unknown (the app's log sink, a component's error boundary)
/// keeps only the Oracle codes of a message from the database – Oracle 23 writes column values into it. Types and stack
/// traces stay, so the log still says where it failed.
/// </summary>
public sealed class LoggedErrorsTests
{
    private const string OracleText =
        "ORA-00001: unique constraint (APP.PK_KUNDEN) violated on table APP.KUNDEN columns (NAME)\nORA-03301: (ORA-00001 details) row with column values (NAME:'Müller')";

    /// <summary>What <c>OracleErrors.Translate</c> makes of it: first line, without the leading code – the value stays.</summary>
    private static DatabaseException Translated() =>
        new(OracleConnectionTester.CleanMessage("ORA-01722: unable to convert string value containing 'Müller' to a number: NAME"), "ORA-01722");

    [Fact]
    public void A_database_error_keeps_only_its_codes()
    {
        var logged = LoggedErrors.ForLog(Thrown(new DatabaseException(OracleText, "ORA-00001")));

        var text = logged.ToString();
        Assert.DoesNotContain("Müller", text);
        Assert.DoesNotContain("Müller", logged.Message);
        Assert.Contains("FerretSharp.Core.Connections.DatabaseException: ORA-00001, ORA-03301", text);
        Assert.Contains(nameof(Thrown), text); // the stack trace stays
    }

    [Fact]
    public void A_database_message_under_wrappers_keeps_only_its_codes()
    {
        // The driver's own exception under FerretSharp's, and a wrapper that copied the message.
        var driver = new InvalidOperationException(OracleText);
        var wrapper = new InvalidOperationException("Shell action failed: " + OracleText, new DatabaseException(OracleText, "ORA-00001", driver));

        var text = LoggedErrors.ForLog(Thrown(wrapper)).ToString();

        Assert.DoesNotContain("Müller", text);
        Assert.Equal(3, text.Split("ORA-00001, ORA-03301").Length - 1);
        Assert.Contains("--- End of inner exception stack trace ---", text);
    }

    [Fact]
    public void A_wrapper_that_copied_a_translated_message_keeps_its_own_words_and_the_codes()
    {
        // FerretSharp's error has no "ORA-01722:" in its message any more, so a copy of it shows no code either.
        var database = Translated();
        var logged = LoggedErrors.ForLog(Thrown(new InvalidOperationException("Plan failed: " + database.Message, database)));

        Assert.DoesNotContain("Müller", logged.ToString());
        Assert.Equal("Plan failed: ORA-01722", logged.Message);
    }

    /// <summary>WP-110: the notice history keeps a notice about Prod without what the database wrote into it.</summary>
    [Fact]
    public void A_text_with_a_database_message_in_it_keeps_its_own_words_and_the_codes()
    {
        var translated = Translated();
        Assert.Equal("Schema not read: ORA-01722", LoggedErrors.WithoutValues("Schema not read: " + translated.Message, translated));
        Assert.Equal("Schema not read: ORA-01722", LoggedErrors.WithoutValues("Schema not read: " + translated.Display, translated));

        var wrapped = new IOException(OracleText, new DatabaseException(OracleText, "ORA-00001"));
        Assert.Equal("Failed: ORA-00001, ORA-03301", LoggedErrors.WithoutValues("Failed: " + OracleText, wrapped));

        Assert.Equal("Failed: disk full", LoggedErrors.WithoutValues("Failed: disk full", new IOException("disk full")));
    }

    [Fact]
    public void An_unobserved_task_error_keeps_only_the_codes_of_each_inner_error()
    {
        var aggregate = new AggregateException(Translated(), new DatabaseException(OracleText, "ORA-00001"), new TimeoutException("Took too long"));

        var logged = LoggedErrors.ForLog(aggregate);
        var text = logged.ToString();

        // Also not in the aggregate's own message, which repeats its inner ones.
        Assert.DoesNotContain("Müller", text);
        Assert.DoesNotContain("Müller", logged.Message);
        Assert.StartsWith("One or more errors occurred. (ORA-01722)", logged.Message);
        Assert.Contains("(Inner Exception #0) FerretSharp.Core.Connections.DatabaseException: ORA-01722", text);
        Assert.Contains("(Inner Exception #1) FerretSharp.Core.Connections.DatabaseException: ORA-00001, ORA-03301", text);
        Assert.Contains("(Inner Exception #2) System.TimeoutException: Took too long", text);
    }

    [Fact]
    public void An_error_without_database_text_is_logged_as_it_is()
    {
        var bug = Thrown(new InvalidOperationException("No tab", new DatabaseException("Changes are being written.")));

        Assert.Same(bug, LoggedErrors.ForLog(bug));
    }

    [Fact]
    public void A_redacted_error_comes_back_as_it_is()
    {
        var once = LoggedErrors.ForLog(new DatabaseException(OracleText, "ORA-00001"));

        Assert.Same(once, LoggedErrors.ForLog(once));
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
