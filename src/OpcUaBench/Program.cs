using System.Globalization;
using Opc.Ua;
using OpcUaBench;

// Usage:
//   OpcUaBench browse
//   OpcUaBench poll <intervalMs> [seconds]
//   OpcUaBench subscribe <publishingMs> <samplingMs> <queueSize> [seconds]
//   OpcUaBench bench [seconds]

const string EndpointUrl = "opc.tcp://localhost:50000";
const string NodePrefix = "FastUInt"; // counters that the simulator increments at a fixed rate

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
CancellationToken ct = cts.Token;

string command = args.Length > 0 ? args[0] : "browse";

await using OpcUaConnection connection = await OpcUaConnection.ConnectAsync(EndpointUrl, ct);
Console.WriteLine($"Connected to {EndpointUrl}");
Console.WriteLine($"Server clock is {connection.ClockOffset.TotalMilliseconds:+0.0;-0.0} ms from the local clock");

List<(string Name, NodeId Id)> variables = await Runs.FindVariablesAsync(connection, NodePrefix, ct);
NodeId[] nodes = [.. variables.Select(v => v.Id)];
Console.WriteLine($"Found {nodes.Length} nodes named {NodePrefix}*");

switch (command)
{
    case "browse":
        foreach ((string name, NodeId id) in variables)
            Console.WriteLine($"  {name,-12} {id}");
        break;

    case "poll":
        Print([await Runs.PollAsync(connection, nodes, int.Parse(args[1]), Seconds(2), ct)]);
        break;

    case "subscribe":
        Print([await Runs.SubscribeAsync(connection, nodes,
            int.Parse(args[1]), int.Parse(args[2]), uint.Parse(args[3]), Seconds(4), ct)]);
        break;

    case "bench":
        var results = new List<RunStats>();
        foreach (int interval in (int[])[1000, 250, 100, 50, 20])
            results.Add(await Step(Runs.PollAsync(connection, nodes, interval, Seconds(1), ct)));
        foreach ((int publish, int sample, uint queue) in ((int, int, uint)[])
                 [(1000, 100, 1), (1000, 100, 10), (1000, 100, 20), (250, 100, 10), (100, 100, 10), (50, 50, 10)])
            results.Add(await Step(Runs.SubscribeAsync(connection, nodes, publish, sample, queue, Seconds(1), ct)));
        Console.WriteLine();
        Print(results);
        break;

    default:
        Console.WriteLine($"Unknown command '{command}'");
        break;
}

TimeSpan Seconds(int argIndex) =>
    TimeSpan.FromSeconds(args.Length > argIndex ? int.Parse(args[argIndex]) : 20);

static async Task<RunStats> Step(Task<RunStats> run)
{
    RunStats stats = await run;
    Console.WriteLine($"  done: {stats.Mode}, {stats.Settings}");
    return stats;
}

static void Print(IEnumerable<RunStats> results)
{
    Console.WriteLine("| Mode | Settings | Messages | Changes seen | Missed | Seen % | Duplicates | Delay avg, ms | Delay p95, ms | Delay max, ms |");
    Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
    foreach (RunStats r in results)
    {
        Console.WriteLine($"| {r.Mode} | {r.Settings} | {r.Messages} | {r.Changes} | {r.Missed} | {r.SeenPercent:F1} | " +
                          $"{r.Duplicates} | {r.DelayAverageMs:F1} | {r.DelayP95Ms:F1} | {r.DelayMaxMs:F1} |");
    }
}
