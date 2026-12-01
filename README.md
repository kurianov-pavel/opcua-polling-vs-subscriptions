# OPC UA: polling vs subscriptions

A small C# client that reads the same PLC tags over OPC UA in two ways, by polling and by
subscription, and measures what each one costs and what it misses.

- Server: [Microsoft OPC PLC](https://github.com/Azure-Samples/iot-edge-opc-plc) simulator in Docker
- Client: .NET 10 console app on `OPCFoundation.NetStandard.Opc.Ua.Client` 2.0.2

## Run it

Start the simulator. It exposes ten counters (`FastUInt1` to `FastUInt10`) that grow by one every 100 ms.

```bash
docker run -d --name opcplc -p 50000:50000 mcr.microsoft.com/iotedge/opc-plc:latest --pn=50000 --aa --ut --fn=10 --vfr=100 --ft=UInt
```

Run the client from `src/OpcUaBench`:

```bash
dotnet run -- browse                      # list the tags
dotnet run -- poll 100 20                 # poll every 100 ms for 20 s
dotnet run -- subscribe 1000 100 10 20    # publish 1000 ms, sample 100 ms, queue 10, for 20 s
dotnet run -- bench 30                    # the full matrix, 30 s per run
```

Stop the simulator when you are done:

```bash
docker rm -f opcplc
```

## What is measured

| Column | Meaning |
|---|---|
| Messages | Read requests sent (polling) or notification messages received (subscription) |
| Changes seen | Values that were new to the client |
| Missed | Changes that happened on the server and never reached the client |
| Duplicates | Values the client already had; only polling produces these |
| Delay | Arrival time minus the source timestamp, corrected for the clock difference |

## Not covered

The sample connects without encryption and logs in anonymously. That is acceptable for a local
simulator only. It also has no reconnect logic.
