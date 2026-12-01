using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace OpcUaBench;

/// <summary>Opens an OPC UA session and keeps what the rest of the sample needs.</summary>
public sealed class OpcUaConnection : IAsyncDisposable
{
    public required ISession Session { get; init; }
    public required ITelemetryContext Telemetry { get; init; }

    /// <summary>Server clock minus client clock, measured at connect time.</summary>
    public TimeSpan ClockOffset { get; private set; }

    public static async Task<OpcUaConnection> ConnectAsync(string endpointUrl, CancellationToken ct)
    {
        ITelemetryContext telemetry = DefaultTelemetry.Create(b => b.SetMinimumLevel(LogLevel.Error));

        var application = new ApplicationInstance(telemetry)
        {
            ApplicationName = "OpcUaBench",
            ApplicationType = ApplicationType.Client
        };

        // The certificate store lives next to the executable, so the sample leaves nothing behind.
        string pkiRoot = Path.Combine(AppContext.BaseDirectory, "pki");
        ApplicationConfiguration config = await application
            .Build("urn:localhost:OpcUaBench", "uri:opcua-polling-vs-subscriptions")
            .AsClient()
            .AddSecurityConfiguration(
                ApplicationConfigurationBuilder.CreateDefaultApplicationCertificates(
                    "CN=OpcUaBench", CertificateStoreType.Directory, Path.Combine(pkiRoot, "own")),
                pkiRoot)
            .SetAutoAcceptUntrustedCertificates(true)
            .CreateAsync(ct);
        await application.CheckApplicationInstanceCertificatesAsync(silent: true, lifeTimeInMonths: null, ct);

        // useSecurity: false picks the endpoint with SecurityPolicy None. Fine for a local simulator only.
        EndpointDescription description =
            await CoreClientUtils.SelectEndpointAsync(config, endpointUrl, useSecurity: false, telemetry, ct)
            ?? throw new InvalidOperationException($"No endpoint found at {endpointUrl}");
        var endpoint = new ConfiguredEndpoint(null, description, EndpointConfiguration.Create(config));

        ISession session = await new DefaultSessionFactory(telemetry).CreateAsync(
            config, endpoint, updateBeforeConnect: false, sessionName: "OpcUaBench",
            sessionTimeout: 60_000, identity: new UserIdentity(), preferredLocales: default, ct);

        var connection = new OpcUaConnection { Session = session, Telemetry = telemetry };
        connection.ClockOffset = await connection.MeasureClockOffsetAsync(ct);
        return connection;
    }

    /// <summary>
    /// Estimates the clock difference the way NTP does: read the server time several times
    /// and trust the sample with the shortest round trip.
    /// </summary>
    private async Task<TimeSpan> MeasureClockOffsetAsync(CancellationToken ct)
    {
        TimeSpan bestRoundTrip = TimeSpan.MaxValue;
        TimeSpan bestOffset = TimeSpan.Zero;

        for (int i = 0; i < 20; i++)
        {
            DateTime sent = DateTime.UtcNow;
            DataValue value = await Session.ReadValueAsync(VariableIds.Server_ServerStatus_CurrentTime, ct);
            DateTime received = DateTime.UtcNow;

            TimeSpan roundTrip = received - sent;
            if (roundTrip < bestRoundTrip)
            {
                bestRoundTrip = roundTrip;
                DateTime serverTime = (DateTime)value.WrappedValue.GetDateTime();
                bestOffset = serverTime - (sent + roundTrip / 2);
            }
        }

        return bestOffset;
    }

    /// <summary>Current time on the server's clock.</summary>
    public DateTime ServerNow => DateTime.UtcNow + ClockOffset;

    public async ValueTask DisposeAsync()
    {
        await Session.CloseAsync(CancellationToken.None);
        Session.Dispose();
    }
}
