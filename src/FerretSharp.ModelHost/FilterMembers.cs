using System.Linq.Expressions;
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

    public static IReadOnlyCollection<(Type Type, string Member)> Of(IModel model)
    {
        var visitor = new FilterMembers();
        foreach (var entity in model.GetEntityTypes())
        {
            try
            {
                visitor.Visit(entity.GetQueryFilter());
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
