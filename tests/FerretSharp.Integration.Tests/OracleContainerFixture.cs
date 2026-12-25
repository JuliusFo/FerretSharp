using System.Globalization;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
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

    /// <summary>Why the listener is not kept up to date (the tests then run, but ORA-12516 may come in bursts).</summary>
    public string? ListenerProblem { get; private set; }

    private readonly Lock _lock = new();
    private Task? _catalogRole;

    /// <summary>GitHub Actions (and most CI systems) set CI=true.</summary>
    internal static bool InCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new OracleBuilder(Image).Build();
            await _container.StartAsync();
            var connectionString = _container.GetConnectionString();
            ListenerProblem = await TryKeepListenerUpToDateAsync();
            ConnectionString = connectionString;
        }
        catch (DockerUnavailableException ex)
        {
            UnavailableReason = $"Docker is not available: {ex.Message}";
        }
        catch (Exception ex) when (!InCi)
        {
            UnavailableReason = $"The Oracle container did not start: {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// The listener counts the sessions it hands over itself and learns the real number only from the instance's next
    /// update. With many short sessions (the app and these tests open them unpooled) it overestimates against the image's
    /// <c>processes=200</c> and refuses every new session for some seconds with ORA-12516 (inside ORA-50201), although
    /// little more than 100 are in use (WP-102). So a session of SYS in the container has the instance report every second
    /// until the container goes: 8 loops of 200 ms sessions for 20 s were refused 528 times without it, never with it.
    /// Before, <c>processes=1000</c> gave headroom, at the price of a restart and a dictionary three to nine times slower,
    /// and only outside the CI – which then ran into ORA-12516 itself.
    /// </summary>
    /// <returns>Null if it runs, otherwise why not.</returns>
    private async Task<string?> TryKeepListenerUpToDateAsync()
    {
        const string script = """
            cat >/tmp/fs_register.sql <<'EOF'
            WHENEVER SQLERROR EXIT FAILURE
            BEGIN
              DBMS_APPLICATION_INFO.SET_MODULE('fs_register', NULL);
              LOOP
                EXECUTE IMMEDIATE 'ALTER SYSTEM REGISTER';
                DBMS_SESSION.SLEEP(1);
              END LOOP;
            END;
            /
            EOF
            nohup bash -c 'while :; do sqlplus -s / as sysdba @/tmp/fs_register.sql; sleep 1; done' >/tmp/fs_register.log 2>&1 </dev/null &
            for i in $(seq 20); do
              sleep 0.5
              echo "SELECT 'ru' || 'ns' FROM v\$session WHERE module = 'fs_register';" | sqlplus -s / as sysdba | grep -q runs && exit 0
            done
            cat /tmp/fs_register.log
            exit 1
            """;
        try
        {
            var result = await _container!.ExecAsync(["bash", "-c", script.ReplaceLineEndings("\n")]);
            return result.ExitCode == 0 ? null : $"exit code {result.ExitCode}: {result.Stdout} {result.Stderr}".Trim();
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// The test user may read the <c>V$</c> views (new sessions of it). Granted once per run: the same grant from several classes
    /// at once ended in ORA-00060. As SYSTEM, which has the app user's password in this image.
    /// </summary>
    public Task GrantCatalogRoleAsync()
    {
        lock (_lock)
        {
            // One that failed is tried again by the next class: kept, a passing error would have failed them all.
            return _catalogRole = _catalogRole is null or { IsCompleted: true, IsCompletedSuccessfully: false } ? GrantAsync() : _catalogRole;
        }

        async Task GrantAsync()
        {
            var (profile, _) = RequireProfile();
            await using var connection = new OracleConnection(new OracleConnectionStringBuilder(RequireConnectionString()) { UserID = "system" }.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"GRANT SELECT_CATALOG_ROLE TO {OracleIdentifier.Quote(profile.EffectiveSchema)}";
            await command.ExecuteNonQueryAsync();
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
