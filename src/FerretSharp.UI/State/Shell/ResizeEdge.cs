namespace FerretSharp.UI.State;

/// <summary>The edge of a panel a <c>ResizeHandle</c> sits on: left and right change the width, top and bottom the height.</summary>
public enum ResizeEdge
{
    Left,
    Right,
    Bottom,

    /// <summary>The top edge of a panel below something else (the dock of "Build query", WP-97): dragging up makes it taller.</summary>
    Top,
}
