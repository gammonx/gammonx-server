using System.Diagnostics.Tracing;

namespace GammonX.Server.Performance.NN;

/// <summary>
/// Sums the runtime's allocation samples per allocated type, to attribute allocation volume to its sources.
/// </summary>
/// <remarks>
/// The runtime raises one <c>GCAllocationTick</c> event per about 100 KB allocated, naming the type of the object that
/// crossed the threshold, so the totals are a statistical estimate over all threads, including the inference worker.
/// Events are dispatched asynchronously; the few that arrive after <see cref="Snapshot"/> are not counted.
/// </remarks>
internal sealed class AllocationTypeSampler : EventListener
{
    private const string RuntimeSourceName = "Microsoft-Windows-DotNETRuntime";
    private const EventKeywords GcKeyword = (EventKeywords)0x1;
    private const string AllocationTickPrefix = "GCAllocationTick";

    private readonly object _gate = new();
    private readonly Dictionary<string, long> _bytesByType = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the sampled bytes per type name, largest first.
    /// </summary>
    /// <returns>The type names with their sampled bytes.</returns>
    public KeyValuePair<string, long>[] Snapshot()
    {
        lock (_gate)
        {
            return _bytesByType.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        }
    }

    /// <inheritdoc />
    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        // called from the base constructor, before the fields of this class are initialized
        if (eventSource.Name == RuntimeSourceName)
        {
            EnableEvents(eventSource, EventLevel.Verbose, GcKeyword);
        }
    }

    /// <inheritdoc />
    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        var isAllocationTick = eventData.EventName?.StartsWith(AllocationTickPrefix, StringComparison.Ordinal) == true;
        if (!isAllocationTick || eventData.PayloadNames == null || eventData.Payload == null)
        {
            return;
        }

        var typeIndex = eventData.PayloadNames.IndexOf("TypeName");
        var amountIndex = eventData.PayloadNames.IndexOf("AllocationAmount64");
        if (typeIndex < 0 || amountIndex < 0)
        {
            return;
        }

        var typeName = eventData.Payload[typeIndex] as string ?? "<unknown>";
        var amount = Convert.ToInt64(eventData.Payload[amountIndex]);
        lock (_gate)
        {
            _bytesByType[typeName] = _bytesByType.GetValueOrDefault(typeName) + amount;
        }
    }
}
