using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The trigger was created, but reading its status or switching it on failed (the connection was lost, a lock): it exists, and
/// FerretSharp had created it with <c>DISABLE</c>. As a plain error it looked as if nothing had changed – the schema was not read
/// again, and nobody knew of a trigger that is off (review 3.83.0 SQL run, A27).
/// </summary>
public sealed class TriggerNotCheckedException(string owner, string name, DatabaseException inner)
    : DatabaseException(TextFormat.Format(OracleText.TriggerNotChecked, $"{owner}.{name}", inner.Message), inner.ErrorCode, inner);
