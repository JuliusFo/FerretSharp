using FerretSharp.Core.Query;

namespace FerretSharp.UI.State;

/// <summary>
/// A click on an FK jump (WP-90): the jump, and whether it opens a tab that stays (Ctrl+click) instead of a preview tab
/// (<see cref="ShellState.Jump"/>).
/// </summary>
public sealed record FkJumpClick(FkJump Jump, bool KeepOpen);
