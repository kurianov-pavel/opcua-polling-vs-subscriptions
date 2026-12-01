using System.Diagnostics;
using Opc.Ua;
using Opc.Ua.Client;

namespace OpcUaBench;

public static class Runs
{
    /// <summary>Walks the address space below the Objects folder and returns variables by name prefix.</summary>
    public static async Task<List<(string Name, NodeId Id)>> FindVariablesAsync(
        OpcUaConnection connection, string namePrefix, CancellationToken ct)
    {
        ISession session = connection.Session;
        var found = new List<(string, NodeId)>();
        var visited = new HashSet<NodeId>();
        var queue = new Queue<NodeId>();
        queue.Enqueue(ObjectIds.ObjectsFolder);

        while (queue.Count > 0)
        {
            NodeId current = queue.Dequeue();
            if (!visited.Add(current)) continue;

            foreach (ReferenceDescription reference in await session.FetchReferencesAsync(current, ct))
            {
                if (!reference.IsForward) continue;
                NodeId child = ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris);
                if (child.NamespaceIndex == 0) continue; // skip the standard server nodes

                string name = reference.BrowseName.Name ?? string.Empty;
                if (reference.NodeClass == NodeClass.Variable && name.StartsWith(namePrefix, StringComparison.Ordinal))
                    found.Add((name, child));
                else if (reference.NodeClass == NodeClass.Object)
                    queue.Enqueue(child);
            }
        }

        return [.. found.OrderBy(v => v.Item1.Length).ThenBy(v => v.Item1, StringComparer.Ordinal)];
    }

    /// <summary>Polling: the client asks for the current values on a timer.</summary>
    public static async Task<RunStats> PollAsync(
        OpcUaConnection connection, IReadOnlyList<NodeId> nodes, int intervalMs, TimeSpan duration, CancellationToken ct)
    {
        var stats = new RunStats("Polling", $"read every {intervalMs} ms");
        ReadValueId[] toRead = [.. nodes.Select(id => new ReadValueId { NodeId = id, AttributeId = Attributes.Value })];

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        var clock = Stopwatch.StartNew();
        do
        {
            ReadResponse response = await connection.Session.ReadAsync(
                null, maxAge: 0, TimestampsToReturn.Source, toRead, ct);
            DateTime arrivedAt = connection.ServerNow;

            stats.CountMessage();
            for (int i = 0; i < response.Results.Count; i++)
            {
                DataValue value = response.Results[i];
                stats.Record(i, value.WrappedValue.GetUInt32(), (DateTime)value.SourceTimestamp, arrivedAt);
            }
        }
        while (clock.Elapsed < duration && await timer.WaitForNextTickAsync(ct));

        return stats;
    }

    /// <summary>Subscription: the server samples the values and pushes the changes.</summary>
    public static async Task<RunStats> SubscribeAsync(
        OpcUaConnection connection, IReadOnlyList<NodeId> nodes,
        int publishingMs, int samplingMs, uint queueSize, TimeSpan duration, CancellationToken ct)
    {
        ISession session = connection.Session;
        var stats = new RunStats("Subscription", $"publish {publishingMs} ms, sample {samplingMs} ms, queue {queueSize}");
        var sync = new object();

        // Version 2.0 of the stack marks the classic Subscription API as obsolete in favour of a
        // managed, options-based model. The classic API is used here on purpose: it maps one to one
        // to the OPC UA services (CreateSubscription, CreateMonitoredItems, Publish) this sample is about.
#pragma warning disable CS0618
        var subscription = new Subscription(session.DefaultSubscription)
        {
            PublishingInterval = publishingMs,
            TimestampsToReturn = TimestampsToReturn.Source,
            PublishingEnabled = true
        };

        var indexByHandle = new Dictionary<uint, int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var item = new MonitoredItem(subscription.DefaultItem)
            {
                StartNodeId = nodes[i],
                AttributeId = Attributes.Value,
                SamplingInterval = samplingMs,
                QueueSize = queueSize,
                DiscardOldest = true
            };
            indexByHandle[item.ClientHandle] = i;
            subscription.AddItem(item);
        }

        // One call per notification message; a message carries every queued value of every item.
        subscription.FastDataChangeCallback = (_, notification, _) =>
        {
            DateTime arrivedAt = connection.ServerNow;
            lock (sync)
            {
                stats.CountMessage();
                foreach (MonitoredItemNotification change in notification.MonitoredItems)
                {
                    stats.Record(indexByHandle[change.ClientHandle], change.Value.WrappedValue.GetUInt32(),
                        (DateTime)change.Value.SourceTimestamp, arrivedAt);
                }
            }
        };
#pragma warning restore CS0618

        session.AddSubscription(subscription);
        await subscription.CreateAsync(ct);

        // The server may revise what the client asked for. Report what it granted, not what was requested.
        MonitoredItem first = subscription.MonitoredItems.First();
        string granted = $"publish {subscription.CurrentPublishingInterval} ms, " +
                         $"sample {first.Status.SamplingInterval} ms, queue {first.Status.QueueSize}";
        lock (sync)
        {
            if (granted != stats.Settings)
                stats.Settings = $"{granted} (asked: {stats.Settings})";
        }

        try
        {
            await Task.Delay(duration, ct);
        }
        finally
        {
            await session.RemoveSubscriptionAsync(subscription, CancellationToken.None);
        }

        lock (sync) return stats;
    }
}
