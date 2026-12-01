namespace OpcUaBench;

/// <summary>
/// Collects what one run saw. The simulator's "fast" nodes are counters that grow by one
/// on every change, so a jump of more than one means the client never saw the values in between.
/// </summary>
public sealed class RunStats(string mode, string settings)
{
    private readonly Dictionary<int, uint> _lastValue = [];
    private readonly List<double> _delaysMs = [];

    public string Mode { get; } = mode;
    public string Settings { get; set; } = settings;

    /// <summary>Read requests sent (polling) or notification messages received (subscription).</summary>
    public int Messages { get; private set; }

    /// <summary>Values that were new to the client.</summary>
    public int Changes { get; private set; }

    /// <summary>Changes that happened on the server but never reached the client.</summary>
    public long Missed { get; private set; }

    /// <summary>Values the client already had. Only polling produces these.</summary>
    public int Duplicates { get; private set; }

    public void CountMessage() => Messages++;

    /// <param name="node">Index of the node in the list of monitored nodes.</param>
    /// <param name="changedAt">Source timestamp: when the value changed on the server.</param>
    /// <param name="arrivedAt">Arrival time, already converted to the server's clock.</param>
    public void Record(int node, uint value, DateTime changedAt, DateTime arrivedAt)
    {
        if (_lastValue.TryGetValue(node, out uint last))
        {
            if (value == last)
            {
                Duplicates++;
                return;
            }

            // Unsigned subtraction also handles the counter wrapping around.
            Missed += unchecked(value - last) - 1;
        }

        _lastValue[node] = value;
        Changes++;
        _delaysMs.Add((arrivedAt - changedAt).TotalMilliseconds);
    }

    public double SeenPercent => Changes + Missed == 0 ? 0 : 100.0 * Changes / (Changes + Missed);
    public double DelayAverageMs => _delaysMs.Count == 0 ? 0 : _delaysMs.Average();
    public double DelayP95Ms => Percentile(0.95);
    public double DelayMaxMs => _delaysMs.Count == 0 ? 0 : _delaysMs.Max();

    private double Percentile(double p)
    {
        if (_delaysMs.Count == 0) return 0;
        double[] sorted = [.. _delaysMs.Order()];
        return sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
    }
}
