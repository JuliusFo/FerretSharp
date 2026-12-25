using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using FerretSharp.Core.ClrModel;
using FerretSharp.ModelHost.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FerretSharp.ModelHost;

/// <summary>
/// Reads the EF Core model of a user's project (ADR 0009) or serves the LINQ console (ADR 0011). Started by FerretSharp
/// with <c>dotnet exec</c> and the project's deps.json, so the project's runtime, EF Core and provider are used.
/// <code>FerretSharp.ModelHost --assembly &lt;Data.dll&gt; --output &lt;result.json&gt; [--context &lt;type name&gt;] [--culture &lt;de-DE&gt;] [--ui-culture &lt;de&gt;]</code>
/// writes a <see cref="ModelHostResult"/> as JSON to <c>--output</c> (not stdout: the project's code may write to the
/// console); exit code 0 with a model, 1 with an error in the result, 2 if not even the result could be written.
/// <code>FerretSharp.ModelHost --assembly &lt;Data.dll&gt; --console &lt;pipe name&gt; [--context …] [--culture …] [--ui-culture …]</code>
/// connects to FerretSharp's named pipe and answers <see cref="LinqRequest"/>s until told to shut down.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Ends the process with the exit code even if the project's code left foreground threads running (a timer, a
    /// background worker): FerretSharp would otherwise wait for its timeout and discard the result already written.
    /// </summary>
    private static void Main(string[] args) => Environment.Exit(Run(args));

    private static int Run(string[] args)
    {
        var options = Arguments.Parse(args);
        // The host's own messages and steps: FerretSharp's UI language (WP-29). Only the texts' culture, not the thread's –
        // that one is the Windows language below. A FerretSharp without --ui-culture gets English.
        AssemblyLoadContext.Default.Resolving += ResolveOwnSatellite;
        ModelHostText.Culture = UiCulture(options.UiCulture);

        // Display names of enum members come from the project's resources in this culture (the Windows language).
        if (options.Culture is { Length: > 0 } culture)
        {
            try
            {
                CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            }
            catch (CultureNotFoundException)
            {
                // unknown culture: keep the system's
            }
        }

        if (options.Console is { } pipe)
        {
            return LinqConsole.Serve(pipe, () => LoadContextType(options));
        }

        if (options.Output is null)
        {
            Console.Error.WriteLine("--output is missing.");
            return 2;
        }

        ModelHostResult result;
        try
        {
            result = ReadModel(options);
        }
        catch (ModelHostException ex)
        {
            result = new ModelHostResult(null, ex.Error);
        }
        catch (Exception ex)
        {
            result = Fail(ModelHostErrorKind.Unexpected, ex.Message, ex);
        }

        try
        {
            Write(result, options.Output);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 2;
        }

        return result.Model is null ? 1 : 0;
    }

    /// <summary>
    /// EF builds a model without a database, the project's code may not: its constructor, its factory and <c>OnModelCreating</c> run
    /// here, with the connection string the project brings, at each connect and after each build. Whatever they send through EF is
    /// stopped (deep review 3.84.0 clr-model, MG-2; decision of the user) – plain ADO.NET of theirs is not seen (ADR 0011).
    /// </summary>
    private static ModelHostResult ReadModel(Arguments options)
    {
        var (contextType, types) = LoadContextType(options);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => EndedByThread(e.ExceptionObject as Exception, contextType, options.Output!);
        // Never ended: a thread of the project may go on after the model was read. No static field of this class – in a project without
        // EF Core its type is missing, and the process would end before it can say so (second pass of the code review).
        var guard = new ScriptGuard.Guard(_ => false, context => new DatabaseStoppedException(Text(ModelHostText.ModelReadStopped, context)));
        _ = guard.Start();
        try
        {
            Step(ModelHostText.StepCreateContext);
            var (context, createdBy) = CreateContext(contextType, types);
            using (context)
            {
                Step(ModelHostText.StepBuildModel);
                var model = BuildModel(context, contextType);
                Step(ModelHostText.StepReadModel);
                var export = ModelReader.Read(model, contextType, createdBy); // runs the project's converters, too
                if (guard.HasStopped)
                {
                    Step(ModelHostText.StepDatabaseStopped); // the project does without it: its model may be another one than with the database
                }

                return new ModelHostResult(export, null);
            }
        }
        catch (ModelHostException ex) when (DatabaseStoppedException.IsReasonOf(ex.InnerException))
        {
            throw new ModelHostException(NeedsDatabase(contextType, ex.Error.Detail)); // the project may have wrapped it in one that says nothing of a database
        }
        catch (ModelHostException ex) when (guard.HasStopped)
        {
            // Something else failed after the project had caught it – or it threw on without the reason.
            throw new ModelHostException(ex.Error with { Message = $"{ex.Error.Message} {ModelHostText.DatabaseStoppedBefore}" });
        }
    }

    private static ModelHostError NeedsDatabase(Type contextType, string? detail) =>
        new(ModelHostErrorKind.ModelNeedsDatabase, Text(ModelHostText.ModelNeedsDatabase, contextType.Name), detail);

    /// <summary>
    /// A thread of the project met the guard and nobody caught it: the process ends, and without a result FerretSharp could only say so.
    /// </summary>
    private static void EndedByThread(Exception? ex, Type contextType, string output)
    {
        if (DatabaseStoppedException.IsReasonOf(ex))
        {
            Monitor.Enter(Writing); // never left: the runtime ends the process then, and the main thread must not write over the reason
            Write(new ModelHostResult(null, NeedsDatabase(contextType, ex!.ToString())), output);
        }
    }

    private static readonly object Writing = new();

    private static void Write(ModelHostResult result, string output)
    {
        lock (Writing)
        {
            File.WriteAllText(output, JsonSerializer.Serialize(result, ModelHostResult.JsonOptions));
        }
    }

    /// <summary>Loads the project's assembly and finds its DbContext type.</summary>
    /// <exception cref="ModelHostException">Nothing to load, no or several contexts.</exception>
    internal static (Type ContextType, Type[] Types) LoadContextType(Arguments options)
    {
        if (options.Assembly is null || !File.Exists(options.Assembly))
        {
            throw Error(ModelHostErrorKind.Arguments, options.Assembly is null
                ? ModelHostText.AssemblyArgumentMissing
                : Text(ModelHostText.AssemblyNotFound, options.Assembly));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(options.Assembly))!;
        // Project references (e.g. the entities) lie next to the assembly; NuGet packages come from the deps.json. What the
        // host brings itself (Roslyn for the LINQ console) lies next to the host, which the project's deps.json does not know.
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (var folder in new[] { directory, HostDirectory })
            {
                // Satellite assemblies (resources of a culture) lie in a folder named after it: de\X.resources.dll.
                var candidate = string.IsNullOrEmpty(name.CultureName)
                    ? Path.Combine(folder, name.Name + ".dll")
                    : Path.Combine(folder, name.CultureName, name.Name + ".dll");
                if (File.Exists(candidate))
                {
                    return context.LoadFromAssemblyPath(candidate);
                }
            }

            return null;
        };

        Step(ModelHostText.StepLoadAssemblies);
        Assembly assembly;
        Type[] types;
        try
        {
            assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(options.Assembly));
            types = LoadableTypes(assembly);
        }
        catch (Exception ex)
        {
            throw Error(ModelHostErrorKind.AssemblyNotLoadable, Text(ModelHostText.AssemblyNotLoadable, Path.GetFileName(options.Assembly), ex.Message), ex);
        }

        var contexts = types.Where(t => typeof(DbContext).IsAssignableFrom(t) && t is { IsAbstract: false, IsGenericTypeDefinition: false }).ToList();
        if (options.Context is { } wanted)
        {
            contexts = contexts.Where(t => t.FullName == wanted || t.Name == wanted).ToList();
        }

        if (contexts.Count == 0)
        {
            throw Error(ModelHostErrorKind.NoContext, options.Context is null
                ? Text(ModelHostText.NoContext, assembly.GetName().Name)
                : Text(ModelHostText.NoContextNamed, assembly.GetName().Name, options.Context));
        }

        if (contexts.Count > 1)
        {
            throw Error(ModelHostErrorKind.SeveralContexts,
                Text(ModelHostText.SeveralContexts, string.Join(", ", contexts.Select(t => t.FullName))));
        }

        return (contexts[0], types);
    }

    /// <exception cref="ModelHostException">The context could not be created.</exception>
    internal static (DbContext Context, string CreatedBy) CreateContext(Type contextType, Type[] types, Action<DbContextOptionsBuilder>? configure = null)
    {
        try
        {
            return ContextFactory.Create(contextType, types, configure);
        }
        catch (ModelHostException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var inner = Unwrap(ex);
            throw Error(ModelHostErrorKind.ContextCreationFailed, Text(ModelHostText.ContextNotCreated, contextType.Name, inner.Message), inner);
        }
    }

    /// <summary>Builds the model: OnModelCreating, conventions, configurations – no database connection.</summary>
    /// <exception cref="ModelHostException">The project's model building failed.</exception>
    internal static Microsoft.EntityFrameworkCore.Metadata.IModel BuildModel(DbContext context, Type contextType)
    {
        try
        {
            return context.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
        }
        catch (Exception ex)
        {
            var inner = Unwrap(ex);
            throw Error(ModelHostErrorKind.ModelBuildFailed, Text(ModelHostText.ModelNotBuilt, contextType.Name, inner.Message), inner);
        }
    }

    /// <summary>Starts a step: reported to FerretSharp as a progress line on stdout (FerretSharp measures the durations).</summary>
    internal static void Step(string name)
    {
        Console.Out.WriteLine(ModelHostResult.ProgressPrefix + name);
        Console.Out.Flush();
    }

    private static Type[] LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>().ToArray();
        }
    }

    /// <summary>The host's own folder (with <c>dotnet exec --depsfile</c>, AppContext.BaseDirectory is not reliably it).</summary>
    private static readonly string HostDirectory = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;

    /// <summary>Fills the placeholders of a <see cref="ModelHostText"/> (numbers in the current culture, as before).</summary>
    internal static string Text(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>
    /// The language of the host's own texts: <c>--ui-culture</c>, English (the neutral resources) without it or for an
    /// unknown culture.
    /// </summary>
    private static CultureInfo UiCulture(string? name)
    {
        if (name is { Length: > 0 })
        {
            try
            {
                return CultureInfo.GetCultureInfo(name);
            }
            catch (CultureNotFoundException)
            {
                // unknown culture: English
            }
        }

        return CultureInfo.InvariantCulture;
    }

    /// <summary>
    /// The host's own satellite assemblies (<c>de\FerretSharp.ModelHost.resources.dll</c>): the project's deps.json does not
    /// know them, and messages may be needed before the project's assembly is loaded.
    /// </summary>
    private static Assembly? ResolveOwnSatellite(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.CultureName) || name.Name != typeof(Program).Assembly.GetName().Name + ".resources")
        {
            return null;
        }

        var candidate = Path.Combine(HostDirectory, name.CultureName, name.Name + ".dll");
        return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
    }

    internal static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: { } inner } ? Unwrap(inner) : ex;

    internal static ModelHostResult Fail(string kind, string message, Exception? ex = null) =>
        new(null, new ModelHostError(kind, message, ex?.ToString()));

    private static ModelHostException Error(string kind, string message, Exception? ex = null) =>
        new(new ModelHostError(kind, message, ex?.ToString()), ex);

    internal sealed record Arguments(string? Assembly, string? Output, string? Context, string? Culture, string? Console, string? UiCulture)
    {
        public static Arguments Parse(string[] args)
        {
            string? Value(string name)
            {
                var index = Array.IndexOf(args, name);
                return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
            }

            return new Arguments(Value("--assembly"), Value("--output"), Value("--context"), Value("--culture"), Value("--console"), Value("--ui-culture"));
        }
    }
}

/// <summary>A failure with a message for the user, reported as the result's error.</summary>
internal sealed class ModelHostException(ModelHostError error, Exception? inner = null) : Exception(error.Message, inner)
{
    public ModelHostError Error { get; } = error;
}
