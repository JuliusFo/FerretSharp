using FerretSharp.Core.Query;

namespace FerretSharp.UI.State;

/// <summary>
/// A click on an FK jump (WP-90): the jump, and whether it opens a tab that stays (Ctrl+click) instead of a preview tab
/// (<see cref="ShellState.Jump"/>), or a linked tab that follows the focused row (Shift+click, the button beside the jump;
/// <see cref="ShellState.OpenLinked"/>, WP-113).
/// </summary>
public sealed record FkJumpClick(FkJump Jump, bool KeepOpen, bool Linked = false);
