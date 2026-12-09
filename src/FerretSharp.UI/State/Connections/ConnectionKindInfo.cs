using FerretSharp.Core.Connections;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// How an environment looks (WP-103): its name (a built-in one translated until the user renames it), short label and color
/// class. Production is always red, whatever color it has – what is red is production, and the other way round.
/// </summary>
public static class ConnectionKindInfo
{
    public static string Label(ConnectionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.Name is { } name)
        {
            return name;
        }

        var kind = environment.Kind;
        return kind == ConnectionKind.Dev ? ConnectionViewText.ConnectionKind_Dev
            : kind == ConnectionKind.Test ? ConnectionViewText.ConnectionKind_Test
            : kind == ConnectionKind.Prod ? ConnectionViewText.ConnectionKind_Prod
            : kind == ConnectionKind.Other ? ConnectionViewText.ConnectionKind_Other
            : ConnectionViewText.ConnectionKind_Unknown;
    }

    public static string Label(ConnectionProfile profile) => Label(profile.Environment);

    /// <summary>
    /// The label in a plain list (an <c>option</c> has no color): production said in words, so two environments of the same
    /// name stay apart (review WP-103); not for the built-in Prod under its own label, which says it already.
    /// </summary>
    public static string Choice(ConnectionEnvironment environment) =>
        environment.IsProduction && !(environment.Kind == ConnectionKind.Prod && environment.Name is null)
            ? Label(environment) + " · " + ConnectionViewText.Environments_ProductionShort
            : Label(environment);

    public static string Short(ConnectionEnvironment environment) => environment.ShortLabel;

    public static string Short(ConnectionProfile profile) => profile.Environment.ShortLabel;

    /// <summary>
    /// The classes that color <c>.dot</c> children (see ferretsharp.css); the short label stays uncolored, except on
    /// production, where it is red – inside an element with the class or carrying it itself (menu heads).
    /// </summary>
    public static string CssClass(ConnectionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsProduction ? "kind-env env-prod" : ColorClass(environment.Color);
    }

    public static string CssClass(ConnectionProfile profile) => CssClass(profile.Environment);

    /// <summary>The class of a palette color (<c>1</c> … <see cref="ConnectionEnvironments.PaletteSize"/>); none for 0.</summary>
    public static string ColorClass(int color) =>
        color is >= 1 and <= ConnectionEnvironments.PaletteSize ? $"kind-env env-c{color}" : "kind-env";
}
