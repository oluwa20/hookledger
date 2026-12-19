using System.Diagnostics;
using System.Globalization;

namespace HookLedger.Data;

/// <summary>
/// The queue message: the ledger row id, then optionally "|" and the W3C traceparent of the request
/// that stored the event, so the worker's work joins the same trace. A bare id (the block 3 format)
/// is still read, so messages already in the queue survive a deploy.
/// </summary>
public static class QueueMessage
{
    private const char Separator = '|';

    public static string Format(long webhookId, string? traceParent) =>
        string.IsNullOrEmpty(traceParent)
            ? webhookId.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{webhookId}{Separator}{traceParent}");

    public static bool TryParse(string text, out long webhookId, out ActivityContext parent)
    {
        parent = default;
        var span = text.AsSpan();
        var split = span.IndexOf(Separator);
        var idPart = split < 0 ? span : span[..split];

        if (!long.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out webhookId))
        {
            return false;
        }

        if (split >= 0)
        {
            // A bad traceparent only costs the link between the two halves of the trace.
            _ = ActivityContext.TryParse(span[(split + 1)..].ToString(), null, out parent);
        }

        return true;
    }
}
