using System.Globalization;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using FerretSharp.Core.Connections;
using Oracle.ManagedDataAccess.Client;
using Testcontainers.Oracle;

[assembly: AssemblyFixture(typeof(FerretSharp.Integration.Tests.OracleContainerFixture))]

namespace FerretSharp.Integration.Tests;

/// <summary>
/// Starts one Oracle Free container per test run. If Docker is not available or the container does not start, tests that
/// call <see cref="RequireConnectionString"/> are skipped with the reason instead of failing – and the tests that need no
/// database still run. In the CI only a missing Docker skips; any other start failure fails the run.
/// </summary>
public sealed class OracleContainerFixture : IAsyncLifetime
{
    public const string Image = "gvenzl/oracle-free:23-slim-faststart";

    private OracleContainer? _container;

    public string? ConnectionString { get; private set; }

    public string? UnavailableReason { get; private set; }

    /// <summary>Why <c>processes</c> could not be raised outside the CI (the tests then run with the image's 200).</summary>
    public string? ProcessesProblem { get; private set; }

    /// <summary>GitHub Actions (and most CI systems) set CI=true.</summary>
    internal static bool InCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new OracleBuilder(Image).Build();
            await _container.StartAsync();
            var connectionString = _container.GetConnectionString();
            if (!InCi)
            {
                ProcessesProblem = await TryRaiseProcessesAsync();
                await WaitForServiceAsync(connectionString);
            }

            // Only now: if the restart or the wait fails, the tests are skipped with the reason instead of failing.
            ConnectionString = connectionString;
        }
        catch (DockerUnavailableException ex)
        {
            UnavailableReason = $"Docker is not available: {ex.Message}";
        }
        catch (Exception ex) when (!InCi)
        {
            UnavailableReason = $"The Oracle container did not start: {ex.GetType().Name}: {ex.Message}"
                + (ProcessesProblem is null ? "" : $" (before: {ProcessesProblem})");
        }
    }

    /// <summary>
    /// The listener counts the sessions it hands over itself and learns the real number only from the instance's next
    /// update. With many short sessions (the app and these tests open them unpooled) it overestimates against the image's
    /// <c>processes=200</c> and refuses every new session for some seconds with ORA-12516 (inside ORA-50201), although
    /// little more than 100 are in use (WP-102: 20–40 failed tests in one of four to seven local runs; measured with 8 loops
    /// of 200 ms sessions: 104 refusals at 200, none at 1000, none with 16 loops). <c>processes</c> is static: the
    /// instance restarts, about 5 s. Only outside the CI: the Linux runner never hit it, and there the integration tests took
    /// 6:19 min instead of about 4 with 1000 (one run; proposal, not confirmed). If raising fails (say a new build of the
    /// image), the tests still run with 200 and <c>OracleSmokeTests</c> fails with the reason instead of every test being
    /// skipped; an instance that does not come back skips them as before.
    /// </summary>
    /// <returns>Null if raised, otherwise why not.</returns>
    private async Task<string?> TryRaiseProcessesAsync()
    {
        const string script = """
            WHENEVER SQLERROR EXIT FAILURE
            ALTER SYSTEM SET processes=1000 SCOPE=SPFILE;
            SHUTDOWN IMMEDIATE
            STARTUP
            ALTER PLUGGABLE DATABASE ALL OPEN;
            EXIT
            """;
        try
        {
            var result = await _container!.ExecAsync(["bash", "-c", $"sqlplus -s / as sysdba <<'EOF'\n{script}\nEOF"]);
            return result.ExitCode == 0 && !result.Stdout.Contains("ORA-", StringComparison.Ordinal)
                ? null
                : $"exit code {result.ExitCode}: {result.Stdout} {result.Stderr}".Trim();
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>After the restart the listener knows the PDB's service only once the instance registers it again.</summary>
    private static async Task WaitForServiceAsync(string connectionString)
    {
        var unpooled = new OracleConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
        var until = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                await using var connection = new OracleConnection(unpooled);
                await connection.OpenAsync();
                return;
            }
            catch (OracleException) when (DateTime.UtcNow < until)
            {
                await Task.Delay(500);
            }
        }
    }

    public string RequireConnectionString()
    {
        Assert.SkipWhen(ConnectionString is null, UnavailableReason ?? "Oracle container was not started.");
        return ConnectionString!;
    }

    /// <summary>A FerretSharp connection profile (host/port + service) pointing at the container, plus its password.</summary>
    public (ConnectionProfile Profile, string Password) RequireProfile()
    {
        var builder = new OracleConnectionStringBuilder(RequireConnectionString());
        // Testcontainers hands out a connect descriptor: (DESCRIPTION=(ADDRESS=(...)(HOST=h)(PORT=p))(CONNECT_DATA=(SERVICE_NAME=s)))
        var match = Regex.Match(
            builder.DataSource,
            @"\(HOST=(?<host>[^)]+)\).*\(PORT=(?<port>\d+)\).*\(SERVICE_NAME=(?<service>[^)]+)\)",
            RegexOptions.IgnoreCase);
        Assert.True(match.Success, $"Unexpected data source format: {builder.DataSource}");

        var address = new HostPortAddress(
            match.Groups["host"].Value,
            int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture),
            match.Groups["service"].Value,
            Sid: null);
        var profile = new ConnectionProfile(Guid.NewGuid(), "Container", ConnectionKind.Test, address, builder.UserID, null, false);
        return (profile, builder.Password);
    }

    /// <summary>
    /// The image turns out-of-band breaks off on the server (<c>DISABLE_OOB=ON</c> in its sqlnet.ora, gvenzl/oci-oracle-xe#43:
    /// they failed through Docker's port proxy; Docker Desktop's loses urgent data). Sessions opened until the result is
    /// disposed negotiate them again; only for tests that run alone (<see cref="SerialTests"/>).
    /// </summary>
    public async Task<IAsyncDisposable> AllowOutOfBandBreaksAsync()
    {
        RequireConnectionString();
        await EditSqlNetAsync("s/^DISABLE_OOB=ON/#DISABLE_OOB=ON/", "^#DISABLE_OOB=ON");
        return new Restore(() => EditSqlNetAsync("s/^#DISABLE_OOB=ON/DISABLE_OOB=ON/", "^DISABLE_OOB=ON"));
    }

    /// <summary>
    /// Runs a script in the container's SQL*Plus as the test user, as someone who got it as a file would: its rules for line breaks,
    /// long lines and <c>;</c> are not the server's. Returns what it printed.
    /// </summary>
    public async Task<string> RunSqlPlusAsync(string script, CancellationToken cancellationToken)
    {
        var (profile, password) = RequireProfile();
        var file = $"/tmp/fs_{Guid.NewGuid():N}.sql";
        await _container!.CopyAsync(System.Text.Encoding.UTF8.GetBytes(script + "\r\nCOMMIT;\r\nEXIT\r\n"), file, ct: cancellationToken);
        var service = ((HostPortAddress)profile.Address).ServiceName;
        var result = await _container.ExecAsync(
            ["bash", "-c", $"NLS_LANG=.AL32UTF8 sqlplus -s {profile.User}/{password}@//localhost:1521/{service} @{file}"], cancellationToken);
        return result.Stdout + result.Stderr;
    }

    /// <summary>The server reads its sqlnet.ora for every new session.</summary>
    private async Task EditSqlNetAsync(string sed, string expected)
    {
        var file = "$ORACLE_HOME/network/admin/sqlnet.ora";
        var result = await _container!.ExecAsync(["bash", "-c", $"sed -i '{sed}' {file} && grep -q '{expected}' {file}"]);
        Assert.True(result.ExitCode == 0, $"sqlnet.ora of the image changed ({sed}): {result.Stderr}");
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
