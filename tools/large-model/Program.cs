// dotnet run --project tools/large-model -- --output <new folder> [--entities 425] [--samples <folder>]
using System.Globalization;
using FerretSharp.LargeModel;

var output = Option("--output");
var entities = int.TryParse(Option("--entities") ?? "425", NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
if (output is null || entities < 1 || entities > ModelPlan.MaxEntities)
{
    Console.Error.WriteLine($"Usage: --output <new folder> [--entities 1-{ModelPlan.MaxEntities}] [--samples <folder>]");
    return 1;
}

output = Path.GetFullPath(output);
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
{
    Console.Error.WriteLine($"{output} is not empty; nothing is deleted or overwritten here.");
    return 1;
}

var samples = Option("--samples") ?? FindSamples(Directory.GetCurrentDirectory()) ?? FindSamples(AppContext.BaseDirectory);
if (samples is null || !File.Exists(Path.Combine(samples, "Directory.Packages.props")))
{
    Console.Error.WriteLine("The samples folder of the repository was not found; name it with --samples.");
    return 1;
}

var plan = ModelPlan.Create(entities);
new ProjectWriter(plan, samples, output).Write();
File.WriteAllText(Path.Combine(output, "schema.sql"), SchemaWriter.Write(plan));
Console.WriteLine($"{plan.Entities.Count} entities, {plan.Entities.Sum(e => e.AllProperties.Count())} properties, "
    + $"{plan.Entities.Sum(e => e.References.Count)} relationships ({plan.Entities.Sum(e => e.References.Count(r => !r.HasConstraint))} without foreign key) in {output}");
return 0;

string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

static string? FindSamples(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "FerretSharp.slnx")))
        {
            return Path.Combine(directory.FullName, "samples");
        }
    }

    return null;
}
