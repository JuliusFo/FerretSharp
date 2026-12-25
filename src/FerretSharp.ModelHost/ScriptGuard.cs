using System.Data.Common;
using System.Diagnostics;
using FerretSharp.ModelHost.Resources;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FerretSharp.ModelHost;

/// <summary>
/// Keeps a console script on the console's own context (R11 A8, ADR 0011): a script is any C#, and a context it builds
/// itself – <c>new AppDbContext()</c>, a design-time factory, its own options – would send <c>SaveChanges</c> or
/// <c>ExecuteDelete</c> straight to the project's database, committed, without a workspace and without showing SQL.
/// Two nets: <see cref="Check"/> refuses such code before the run; <see cref="Guard"/> stops every EF connection and
/// command of a context without the console's interceptors while it runs (a project method that builds its own
/// context) – and, while the model is read, of every context (<see cref="Program"/>). The console's own context carries a placeholder connection string, so a connection taken from it reaches
/// no database either (code review R11 #1). A trip wire against habits, not a sandbox: reflection, <c>dynamic</c> or
/// plain ADO.NET with a connection string of its own behind the project's methods pass the checks.
/// </summary>
internal static class ScriptGuard
{
    internal const string DiagnosticId = "FERRET01";

    /// <summary>
    /// Object creations, ADO.NET calls and values in the script that could reach a database past the console, and
    /// <c>#load</c>/<c>#r</c>, which bring code this check does not see.
    /// </summary>
    public static IEnumerable<Diagnostic> Check(Compilation compilation, SyntaxTree tree)
    {
        var known = new Known(compilation);
        var model = compilation.GetSemanticModel(tree);
        var root = tree.GetCompilationUnitRoot();
        foreach (var directive in root.GetLoadDirectives().Concat<DirectiveTriviaSyntax>(root.GetReferenceDirectives()))
        {
            yield return Refused(directive, Program.Text(ModelHostText.ScriptLoadsCode, "#" + directive.DirectiveNameToken.Text));
        }

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case BaseObjectCreationExpressionSyntax creation
                    when model.GetTypeInfo(creation).Type is INamedTypeSymbol type && known.Builds(type):
                    yield return Refused(creation, Program.Text(ModelHostText.ScriptBuildsContext, type.Name));
                    break;
                case InvocationExpressionSyntax invocation
                    when model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { IsStatic: false } method && known.IsAdo(method.ContainingType):
                    yield return Refused(invocation, Program.Text(ModelHostText.ScriptUsesConnection, method.ContainingType.Name + "." + method.Name));
                    break;
                case ExpressionSyntax expression when Yields(expression)
                    && (model.GetTypeInfo(expression).Type ?? model.GetTypeInfo(expression).ConvertedType) is INamedTypeSymbol type && known.IsConnection(type):
                    // A connection as a value (GetDbConnection(), a factory, a property): an extension method like Dapper's
                    // takes it to the database past both the check above and EF (code review R11 #1). A command as a value
                    // stays allowed (CreateDbCommand().CommandText shows the SQL); running it is refused above (#8).
                    yield return Refused(expression, Program.Text(ModelHostText.ScriptHoldsConnection, type.Name));
                    break;
            }
        }
    }

    /// <summary>
    /// An expression that produces a value – not a plain name (a variable's value was refused where it came from) and
    /// not the creation of one (refused above).
    /// </summary>
    private static bool Yields(ExpressionSyntax expression) =>
        expression is InvocationExpressionSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax
            or ConditionalAccessExpressionSyntax or CastExpressionSyntax or BinaryExpressionSyntax or AwaitExpressionSyntax
            or ConditionalExpressionSyntax or SwitchExpressionSyntax;

    private static Diagnostic Refused(SyntaxNode node, string message) => Diagnostic.Create(
        new DiagnosticDescriptor(DiagnosticId, message, "{0}", "FerretSharp", DiagnosticSeverity.Error, isEnabledByDefault: true),
        node.GetLocation(), message);

    /// <summary>The types the check looks for, as the script's compilation knows them (missing ones match nothing).</summary>
    private sealed class Known(Compilation compilation)
    {
        private readonly INamedTypeSymbol? _context = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext");
        private readonly INamedTypeSymbol? _optionsBuilder = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContextOptionsBuilder");
        private readonly INamedTypeSymbol? _designFactory = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory`1");
        private readonly INamedTypeSymbol? _connection = compilation.GetTypeByMetadataName("System.Data.Common.DbConnection");
        private readonly INamedTypeSymbol? _dataSource = compilation.GetTypeByMetadataName("System.Data.Common.DbDataSource");
        private readonly INamedTypeSymbol? _command = compilation.GetTypeByMetadataName("System.Data.Common.DbCommand");
        private readonly INamedTypeSymbol? _iConnection = compilation.GetTypeByMetadataName("System.Data.IDbConnection");
        private readonly INamedTypeSymbol? _iCommand = compilation.GetTypeByMetadataName("System.Data.IDbCommand");

        /// <summary>A context, its options, a design-time factory or a connection – each a way to a database of its own.</summary>
        public bool Builds(INamedTypeSymbol type) =>
            Derives(type, _context) || Derives(type, _optionsBuilder) || Derives(type, _connection) || Derives(type, _dataSource)
            || Implements(type, _iConnection)
            || (_designFactory is not null && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, _designFactory)));

        /// <summary>A connection or command used directly: opening, executing, creating commands.</summary>
        public bool IsAdo(INamedTypeSymbol type) =>
            IsConnection(type) || Derives(type, _command) || Implements(type, _iCommand);

        /// <summary>A way to the database that a script could hand to a method that opens it.</summary>
        public bool IsConnection(INamedTypeSymbol type) =>
            Derives(type, _connection) || Derives(type, _dataSource) || Implements(type, _iConnection);

        private static bool Derives(INamedTypeSymbol type, INamedTypeSymbol? baseType)
        {
            for (var current = type; baseType is not null && current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol? @interface) =>
            @interface is not null && (SymbolEqualityComparer.Default.Equals(type, @interface)
                                       || type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, @interface)));
    }

    /// <summary>
    /// Watches EF's diagnostics in the host's process: opening a connection or executing a command of a context that is not
    /// allowed to – in the console one without its interceptors – throws before anything is sent.
    /// </summary>
    /// <param name="refusal">The exception to throw, for the name of the context's type.</param>
    internal sealed class Guard(Func<DbContext, bool> isAllowed, Func<string, Exception> refusal) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        private static readonly string?[] Watched = [RelationalEventId.ConnectionOpening.Name, RelationalEventId.CommandExecuting.Name];

        private readonly List<IDisposable> _subscriptions = [];

        /// <summary>Something was stopped, whatever the project's code made of the exception.</summary>
        public bool HasStopped { get; private set; }

        /// <summary>Watches every EF listener there is and every one created later (one per internal service provider).</summary>
        public IDisposable Start() => DiagnosticListener.AllListeners.Subscribe(this);

        void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
        {
            if (listener.Name == DbLoggerCategory.Name)
            {
                lock (_subscriptions)
                {
                    _subscriptions.Add(listener.Subscribe(this, name => Watched.Contains(name)));
                }
            }
        }

        void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> value)
        {
            var context = value.Value switch
            {
                ConnectionEventData connection => connection.Context,
                CommandEventData command => command.Context,
                _ => null,
            };
            if (context is null || !isAllowed(context))
            {
                HasStopped = true;
                throw refusal(context?.GetType().Name ?? "DbContext");
            }
        }

        void IObserver<DiagnosticListener>.OnCompleted()
        {
        }

        void IObserver<DiagnosticListener>.OnError(Exception error)
        {
        }

        void IObserver<KeyValuePair<string, object?>>.OnCompleted()
        {
        }

        void IObserver<KeyValuePair<string, object?>>.OnError(Exception error)
        {
        }
    }
}

/// <summary>
/// An access to a database stopped while the model is read. A <see cref="DbException"/>, as code that can do without the database
/// expects one when it is not there (<c>catch (DbException)</c>; the provider's own exception is sealed).
/// </summary>
internal sealed class DatabaseStoppedException(string message) : DbException(message)
{
    /// <summary>Whether it is the reason of <paramref name="ex"/>, also wrapped by the project.</summary>
    public static bool IsReasonOf(Exception? ex) => ex switch
    {
        null => false,
        DatabaseStoppedException => true,
        AggregateException several => several.InnerExceptions.Any(IsReasonOf),
        _ => IsReasonOf(ex.InnerException),
    };
}
