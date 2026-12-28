using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.Core.Connections;
using FerretSharp.Testing;
using NSubstitute;
using System.IO.Compression;
using System.Text;
using static FerretSharp.Core.Tests.Connections.Transfer.ImportSamples;

namespace FerretSharp.Core.Tests.Connections.Transfer;

/// <summary>Files that are damaged, too large or of another format: what can be read is, the rest says why (WP-35 and its reviews).</summary>
public class ImportDamagedFilesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A zip whose entries hold DBeaver's data sources without a connection, padded with blanks to the given lengths (packed to a few KB each).</summary>
    private static byte[] ZipWith(params (string Name, long Length)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var block = new byte[1024 * 1024];
            Array.Fill(block, (byte)' ');
            foreach (var (name, length) in entries)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                var head = "{\"connections\":{}"u8.ToArray();
                entry.Write(head);
                for (var left = length - head.Length - 1; left > 0; left -= block.Length)
                {
                    entry.Write(block, 0, (int)Math.Min(left, block.Length));
                }

                entry.WriteByte((byte)'}');
            }
        }

        return buffer.ToArray();
    }

    private static byte[] ZipWithEntries(int count)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < count; i++)
            {
                zip.CreateEntry($"projects/P/{i}");
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Review 3.31.0, A45: a data-sources file whose root is no object ended the import with a technical error.</summary>
    [Fact]
    public void A_project_export_with_a_damaged_data_sources_file_is_reported_as_unknown()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("projects/General/");
            using var stream = zip.CreateEntry("projects/General/.dbeaver/data-sources.json").Open();
            stream.Write(Utf8("[ 1, 2 ]"));
        }

        var error = Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(buffer.ToArray(), Ct));

        Assert.DoesNotContain("InvalidOperation", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_is_read()
    {
        byte[] content = [0xef, 0xbb, 0xbf, .. Utf8(SqlDeveloperExport)];

        Assert.Single(ConnectionImportReader.Read(content, Ct).Candidates);
    }

    [Fact]
    public void A_FerretSharp_file_with_a_broken_address_or_a_newer_format_is_refused_with_a_message()
    {
        const string NoType = """{ "format": "ferretsharp-connections", "version": 1, "connections": [ { "name": "X", "kind": "dev", "address": { "alias": "A" }, "user": "u" } ] }""";
        const string Newer = """{ "format": "ferretsharp-connections", "version": 4, "connections": [ { "name": "X", "kind": "dev", "address": { "type": "ldap", "url": "x" }, "user": "u" } ] }""";

        var broken = Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(Utf8(NoType), Ct));
        var newer = Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(Utf8(Newer), Ct));

        Assert.StartsWith("Die Datei ist kein gültiges JSON:", broken.Message);
        Assert.Equal("Die Datei stammt aus einer neueren Version von FerretSharp (Format 4).", newer.Message);
    }

    [Fact]
    public void A_damaged_project_export_and_one_with_too_many_entries_are_refused()
    {
        var export = DbeaverExport("General");
        var truncated = export[..(export.Length / 2)];

        var damaged = Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(truncated, Ct));
        var many = Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(ZipWithEntries(10_001), Ct));

        Assert.StartsWith("Die Datei ließ sich nicht lesen:", damaged.Message);
        Assert.Equal("Die Datei ist zu groß für eine Verbindungsdatei (mehr als 16 MB).", many.Message);
    }

    /// <summary>
    /// Review 3.83.0, A14: a small file with thousands of connections held every window of the app – each was compared with all the
    /// others, on every render.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void More_connections_than_anyone_keeps_are_refused(int beyond, bool refused)
    {
        var connections = Enumerable.Range(1, ImportLimits.MaxConnections + beyond).Select(i =>
            $$$"""{"name":"c{{{i}}}","type":"jdbc","info":{"OracleConnectionType":"BASIC","RaptorConnectionType":"Oracle","serviceName":"S{{{i}}}","hostname":"db","port":"1521","user":"u"}}""");
        var file = Encoding.UTF8.GetBytes("{\"connections\":[" + string.Join(",", connections) + "]}");

        var error = Record.Exception(() => ConnectionImportReader.Read(file, Ct));

        Assert.Equal(refused ? typeof(ConnectionImportException) : null, error?.GetType());
        Assert.StartsWith(refused ? "Die Datei enthält mehr als " : "", error?.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// Review 3.54.0, C2: the limits against another person's file had no test – one entry beyond 16 MB (a few KB packed),
    /// entries beyond 64 MB together, a file beyond 16 MB on disk. Simplified to "read it all", any of them took the app
    /// down with a zip bomb.
    /// </summary>
    [Fact]
    public async Task A_huge_entry_entries_beyond_the_zip_limit_and_a_huge_file_are_refused()
    {
        const string TooLarge = "Die Datei ist zu groß für eine Verbindungsdatei (mehr als 16 MB).";
        var huge = ZipWith(("projects/P/.dbeaver/data-sources.json", ImportLimits.MaxFileBytes + 1));
        var many = ZipWith([.. Enumerable.Range(1, 5).Select(i => ($"projects/P/.dbeaver/data-sources-{i}.json", 15L * 1024 * 1024))]);
        using var folder = new TestFolder();
        var file = folder.Combine("connections.json");
        using (var stream = File.Create(file))
        {
            stream.SetLength(ImportLimits.MaxFileBytes + 1);
        }

        Assert.Equal(TooLarge, Assert.Throws<ConnectionImportException>(() => DbeaverConnections.ReadExport(huge, Ct)).Message);
        Assert.Equal(TooLarge, Assert.Throws<ConnectionImportException>(() => DbeaverConnections.ReadExport(many, Ct)).Message);
        Assert.Equal(TooLarge, (await Assert.ThrowsAsync<ConnectionImportException>(() => ConnectionImportReader.ReadFileAsync(file, Ct))).Message);
    }

    [Fact]
    public void Reading_a_project_export_can_be_canceled()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.Throws<OperationCanceledException>(() => ConnectionImportReader.Read(DbeaverExport("General"), canceled.Token));
    }

    /// <summary>OI6: one value that is no text (a lone surrogate) cost the whole file.</summary>
    [Fact]
    public void A_value_that_is_no_text_costs_only_itself()
    {
        const string File = """
            { "connections": [
              { "info": { "OracleConnectionType": "BASIC", "hostname": "db01", "serviceName": "S", "user": "\ud800" }, "name": "A" },
              { "info": { "OracleConnectionType": "BASIC", "hostname": "db02", "serviceName": "S", "user": "b" }, "name": "B" } ] }
            """;

        var file = ConnectionImportReader.Read(Utf8(File), Ct);

        Assert.Equal(["", "b"], file.Candidates.Select(c => c.Profile!.User));
    }

    /// <summary>OI6: a file saved as ANSI (Windows-1252) was refused as a whole for one umlaut.</summary>
    [Fact]
    public void A_file_saved_as_ANSI_is_read()
    {
        var ansi = Encoding.Latin1.GetBytes("""{ "connections": [ { "info": { "hostname": "db01", "serviceName": "S", "user": "u" }, "name": "Kasse Süd" } ] }""");

        Assert.Equal("Kasse Süd", Assert.Single(ConnectionImportReader.Read(ansi, Ct).Candidates).Name);
    }

    /// <summary>OI6: a user that is no text threw instead of leaving the users empty.</summary>
    [Fact]
    public void Credentials_with_a_user_that_is_no_text_leave_the_users_empty() =>
        Assert.Empty(DbeaverCredentials.ReadUsers(DbeaverCredentialsFile("""{"a":{"#connection":{"user":"\ud800"}}}""")));

    /// <summary>OI6: the version as text threw an InvalidOperationException; it is read, and a newer one still refused.</summary>
    [Fact]
    public void A_version_that_is_text_is_read_like_the_number()
    {
        static ImportFile Read(string version) => ConnectionImportReader.Read(
            Utf8($$"""{ "format": "ferretsharp-connections", "version": {{version}}, "connections": [] }"""), Ct);

        Assert.Empty(Read("\"1\"").Candidates);
        Assert.Contains("Format 99", Assert.Throws<ConnectionImportException>(() => Read("\"99\"")).Message, StringComparison.Ordinal);
    }

    /// <summary>OI6: one damaged project of an installation kept the connections of all others out.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("{}")]
    public async Task A_damaged_project_does_not_keep_the_others_out(string damaged)
    {
        using var folder = new TestFolder();
        foreach (var (project, content) in new[] { ("General", DbeaverDataSources), ("Alt", damaged) })
        {
            var dbeaver = Directory.CreateDirectory(folder.Combine(ConnectionInstallations.DbeaverWorkspace, project, ".dbeaver")).FullName;
            await File.WriteAllTextAsync(Path.Combine(dbeaver, "data-sources.json"), content, Ct);
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (project, content) in new[] { ("Alt", damaged), ("General", DbeaverDataSources) })
            {
                using var stream = zip.CreateEntry($"projects/{project}/.dbeaver/data-sources.json").Open();
                stream.Write(Utf8(content));
            }
        }

        var installed = await ConnectionInstallations.ReadAsync(Assert.Single(ConnectionInstallations.Find(folder.Path)), Ct);
        var exported = ConnectionImportReader.Read(buffer.ToArray(), Ct);

        Assert.Equal((4, 4), (installed.Candidates.Count, exported.Candidates.Count));
        Assert.All([installed, exported], file => Assert.Equal("Alt", Assert.Single(file.Skipped!).Name));
    }

    /// <summary>
    /// Code review R23, 9: each damaged entry counted as 16 MB unpacked, so the fifth refused the file. What really unpacks to too
    /// much still does.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_damaged_entries_of_an_export_cost_only_themselves(bool tooLarge)
    {
        static string Entry(string project) => $"projects/{project}/.dbeaver/data-sources.json";
        var projects = Enumerable.Range(1, 6).Select(i => $"Alt{i}").ToList();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var project in projects.Append("General"))
            {
                using var stream = zip.CreateEntry(Entry(project)).Open();
                stream.Write(project == "General" ? Utf8(DbeaverDataSources) : tooLarge ? new byte[ImportLimits.MaxFileBytes] : Utf8("{ }"));
            }
        }

        var bytes = buffer.ToArray();
        foreach (var name in tooLarge ? [] : projects.Select(p => Utf8(Entry(p))))
        {
            bytes[bytes.AsSpan().IndexOf(name) + name.Length] = 0x07; // behind the local header: a kind of block deflate does not have
        }

        if (tooLarge)
        {
            Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(bytes, Ct));
            return;
        }

        var file = ConnectionImportReader.Read(bytes, Ct);

        Assert.Equal(4, file.Candidates.Count);
        Assert.Equal(projects, file.Skipped!.Select(s => s.Name));
    }
}
