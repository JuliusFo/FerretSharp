using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FerretSharp.ModelHost;

/// <summary>
/// The members the model's query filters name (<c>HasQueryFilter(k => k.TenantId == _tenant)</c>), also by string
/// (<c>EF.Property&lt;int&gt;(k, "TenantId")</c>) and in a filter built elsewhere: every query needs their columns.
/// </summary>
internal sealed class FilterMembers : ExpressionVisitor
{
    private readonly HashSet<(Type, string)> _found = [];

    /// <summary>
    /// The filters of an entity, looked up by name: <c>GetDeclaredQueryFilters()</c> since EF Core 10, which has several of them with names,
    /// <c>GetQueryFilter()</c> before – EF Core 11 no longer has it, and called directly no model of a project on it loaded (review 3.86.0,
    /// A3; as <c>ModelReader.FindDiscriminator</c>).
    /// </summary>
    private static readonly MethodInfo? Declared = Method("GetDeclaredQueryFilters");

    private static readonly MethodInfo? Single = Method("GetQueryFilter");

    private static MethodInfo? Method(string name) => typeof(IReadOnlyEntityType).GetInterfaces().Prepend(typeof(IReadOnlyEntityType))
        .Select(i => i.GetMethod(name, Type.EmptyTypes)).FirstOrDefault(m => m is not null);

    private static IEnumerable<Expression?> FiltersOf(IReadOnlyEntityType entity)
    {
        if (Declared is null)
        {
            return [Single?.Invoke(entity, null) as Expression];
        }

        var expression = Declared.ReturnType.GetGenericArguments().FirstOrDefault()?.GetProperty("Expression");
        return Declared.Invoke(entity, null) is IEnumerable filters ? filters.Cast<object>().Select(f => expression?.GetValue(f) as Expression).ToList() : [];
    }

    public static IReadOnlyCollection<(Type Type, string Member)> Of(IModel model)
    {
        var visitor = new FilterMembers();
        foreach (var entity in model.GetEntityTypes())
        {
            try
            {
                foreach (var filter in FiltersOf(entity))
                {
                    visitor.Visit(filter);
                }
            }
            catch (Exception)
            {
                // An expression node of a provider or library that cannot be walked: what was found until then counts.
            }
        }

        return visitor._found;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is { } owner)
        {
            _found.Add((owner.Type, node.Member.Name));
        }

        return base.VisitMember(node);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        // EF.Property<T>(entity, "Name") and entity["Name"]
        var (owner, name) = node.Method.DeclaringType == typeof(EF) && node.Method.Name == nameof(EF.Property) ? (node.Arguments[0], node.Arguments[1])
            : node is { Object: { } target, Method.Name: "get_Item", Arguments: [var key] } ? (target, key)
            : (null, null);
        if (owner is not null && name is ConstantExpression { Value: string member })
        {
            _found.Add(((owner is UnaryExpression { NodeType: ExpressionType.Convert } converted ? converted.Operand : owner).Type, member));
        }

        return base.VisitMethodCall(node);
    }
}
