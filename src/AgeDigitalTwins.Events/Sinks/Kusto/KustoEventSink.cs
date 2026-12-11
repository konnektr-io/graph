using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgeDigitalTwins.Events.Abstractions;
using AgeDigitalTwins.Events.Core.Events;
using Azure.Core;
using Kusto.Data;
using Kusto.Data.Common;
using Kusto.Data.Ingestion;
using Kusto.Ingest;

namespace AgeDigitalTwins.Events.Sinks.Kusto;

public class KustoEventSink : IEventSink, IDisposable
{
    private readonly KustoSinkOptions _options;
    private readonly IKustoQueuedIngestClient _ingestClient;
    private readonly ILogger _logger;
    private readonly Dictionary<string, KustoQueuedIngestionProperties> _ingestionProperties;
    private readonly string _telemetryEventType;
    private bool _isHealthy = true;

    public KustoEventSink(KustoSinkOptions options, TokenCredential credential, ILogger logger)
    {
        _options = options;
        _logger = logger;

        var kustoConnectionStringBuilder = new KustoConnectionStringBuilder(
            _options.IngestionUri,
            _options.Database
        ).WithAadAzureTokenCredentialsAuthentication(credential);
        _ingestClient = KustoIngestFactory.CreateQueuedIngestClient(kustoConnectionStringBuilder);

        // Define the default ingestion properties for each event type
        var defaultIngestionProperties = new Dictionary<
            SinkEventType,
            KustoQueuedIngestionProperties
        >
        {
            {
                SinkEventType.PropertyEvent,
                new KustoQueuedIngestionProperties(
                    _options.Database,
                    _options.PropertyEventsTable ?? "AdtPropertyEvents"
                )
                {
                    ReportLevel = IngestionReportLevel.FailuresAndSuccesses,
                    ReportMethod = IngestionReportMethod.Table,
                    Format = DataSourceFormat.json,
                    IngestionMapping = new IngestionMapping
                    {
                        IngestionMappingKind = IngestionMappingKind.Json,
                        IngestionMappings = BuildPropertyEventMappings(options.TrackLastUpdatedBy),
                    },
                }
            },
            {
                SinkEventType.TwinLifecycle,
                new KustoQueuedIngestionProperties(
                    _options.Database,
                    _options.TwinLifeCycleEventsTable ?? "AdtTwinLifeCycleEvents"
                )
                {
                    ReportLevel = IngestionReportLevel.FailuresAndSuccesses,
                    ReportMethod = IngestionReportMethod.Table,
                    Format = DataSourceFormat.json,
                    IngestionMapping = new IngestionMapping
                    {
                        IngestionMappingKind = IngestionMappingKind.Json,
                        IngestionMappings = BuildTwinLifecycleEventMappings(options.TrackLastUpdatedBy),
                    },
                }
            },
            {
                SinkEventType.RelationshipLifecycle,
                new KustoQueuedIngestionProperties(
                    _options.Database,
                    _options.RelationshipLifeCycleEventsTable ?? "AdtRelationshipLifeCycleEvents"
                )
                {
                    ReportLevel = IngestionReportLevel.FailuresAndSuccesses,
                    ReportMethod = IngestionReportMethod.Table,
                    Format = DataSourceFormat.json,
                    IngestionMapping = new IngestionMapping
                    {
                        IngestionMappingKind = IngestionMappingKind.Json,
                        IngestionMappings = BuildRelationshipLifecycleEventMappings(options.TrackLastUpdatedBy),
                    },
                }
            },
            {
                SinkEventType.Telemetry,
                new KustoQueuedIngestionProperties(
                    _options.Database,
                    _options.TelemetryEventsTable ?? "AdtTelemetryEvents"
                )
                {
                    ReportLevel = IngestionReportLevel.FailuresAndSuccesses,
                    ReportMethod = IngestionReportMethod.Table,
                    Format = DataSourceFormat.json,
                    IngestionMapping = new IngestionMapping
                    {
                        IngestionMappingKind = IngestionMappingKind.Json,
                        IngestionMappings = BuildTelemetryEventMappings(),
                    },
                }
            },
        };

        var mappings = TelemetryHistoryEvent.WithTelemetryMapping(_options.EventTypeMappings);
        _telemetryEventType = mappings[SinkEventType.Telemetry];

        // Build the _ingestionProperties dictionary using mapped event types if present
        _ingestionProperties = [];
        foreach (var mapping in mappings)
        {
            if (defaultIngestionProperties.TryGetValue(mapping.Key, out var prop))
            {
                _ingestionProperties[mapping.Value] = prop;
            }
        }
    }

    public string Name => _options.Name;

    /// <summary>
    /// Indicates whether the Kusto ingest client is healthy and able to send events.
    /// </summary>
    public bool IsHealthy => _isHealthy;

    public async Task SendEventsAsync(
        IEnumerable<CloudNative.CloudEvents.CloudEvent> cloudEvents,
        CancellationToken cancellationToken = default
    )
    {
        var eventsByType = cloudEvents.GroupBy(e => e.Type);

        foreach (var eventGroup in eventsByType)
        {
            try
            {
                var eventType = eventGroup.Key;
                if (eventType is null)
                {
                    _logger.LogWarning(
                        "Skipping event for sink '{SinkName}': Event type is null",
                        Name
                    );
                    continue;
                }

                if (!_ingestionProperties.TryGetValue(eventType, out var ingestionProperties))
                {
                    _logger.LogWarning(
                        "Skipping event for sink '{SinkName}': Unsupported event type: {EventType}",
                        Name,
                        eventType
                    );
                    continue;
                }

                using var stream = new MemoryStream();
                using (var writer = new StreamWriter(stream, Encoding.UTF8, 4096, true))
                {
                    foreach (var cloudEvent in eventGroup)
                    {
                        var isTelemetry = string.Equals(
                            eventType,
                            _telemetryEventType,
                            StringComparison.Ordinal
                        );
                        var body = isTelemetry
                            ? TelemetryHistoryEvent.CreateBody(cloudEvent)
                            : cloudEvent.Data as JsonObject;
                        if (body is null)
                        {
                            _logger.LogError(
                                "Skipping event for sink '{SinkName}': Data must be a JSON object",
                                Name
                            );
                            continue;
                        }

                        var jsonData = JsonSerializer.Serialize(body);
                        await writer.WriteLineAsync(jsonData);
                    }
                }
                stream.Position = 0;

                IKustoIngestionResult ingestionResult = await _ingestClient.IngestFromStreamAsync(
                    stream,
                    ingestionProperties
                );
                ingestionResult
                    .GetIngestionStatusCollection()
                    .ToList()
                    .ForEach(status =>
                    {
                        if (status.Status != Status.Pending && status.Status != Status.Succeeded)
                        {
                            _isHealthy = false;
                            _logger.LogError(
                                "Queued ingestion to Kusto sink '{SinkName}' reported an immediate failure: {Status}",
                                Name,
                                JsonSerializer.Serialize(status)
                            );
                        }
                        else
                        {
                            _isHealthy = true;
                            _logger.LogDebug(
                                "Queued ingestion to Kusto sink '{SinkName}' accepted with status: {Status}. Final result is determined asynchronously by ADX (check '.show ingestion failures').",
                                Name,
                                JsonSerializer.Serialize(status)
                            );
                        }
                    });
                _logger.LogInformation(
                    "Queued {EventCount} event(s) of type {EventType} with source {EventSource} for ingestion to Kusto sink '{SinkName}'. Final ingestion status is asynchronous.",
                    eventGroup.Count(),
                    eventType,
                    eventGroup.FirstOrDefault()?.Source?.ToString() ?? "unknown",
                    Name
                );
            }
            catch (Exception ex)
            {
                _isHealthy = false;
                _logger.LogError(
                    ex,
                    "Ingestion failed for sink {SinkName}: {Reason}",
                    Name,
                    ex.Message
                );
                throw;
            }
        }
    }

    internal static List<ColumnMapping> BuildPropertyEventMappings(bool trackLastUpdatedBy)
    {
        var mappings = new List<ColumnMapping>
        {
            new("TimeStamp", "datetime", new() { { MappingConsts.Path, "$.timeStamp" } }),
            new(
                "SourceTimeStamp",
                "datetime",
                new() { { MappingConsts.Path, "$.sourceTimeStamp" } }
            ),
            new("ServiceId", "string", new() { { MappingConsts.Path, "$.serviceId" } }),
            new("Id", "string", new() { { MappingConsts.Path, "$.id" } }),
            new("ModelId", "string", new() { { MappingConsts.Path, "$.modelId" } }),
            new("Key", "string", new() { { MappingConsts.Path, "$.key" } }),
            new("Value", "dynamic", new() { { MappingConsts.Path, "$.value" } }),
            new(
                "RelationshipTarget",
                "string",
                new() { { MappingConsts.Path, "$.relationshipTarget" } }
            ),
            new("RelationshipId", "string", new() { { MappingConsts.Path, "$.relationshipId" } }),
            new("Action", "string", new() { { MappingConsts.Path, "$.action" } }),
        };
        if (trackLastUpdatedBy)
        {
            mappings.Add(
                new("UpdatedBy", "string", new() { { MappingConsts.Path, "$.updatedBy" } })
            );
        }
        return mappings;
    }

    internal static List<ColumnMapping> BuildTwinLifecycleEventMappings(bool trackLastUpdatedBy)
    {
        var mappings = new List<ColumnMapping>
        {
            new("TimeStamp", "datetime", new() { { MappingConsts.Path, "$.timeStamp" } }),
            new("ServiceId", "string", new() { { MappingConsts.Path, "$.serviceId" } }),
            new("TwinId", "string", new() { { MappingConsts.Path, "$.twinId" } }),
            new("Action", "string", new() { { MappingConsts.Path, "$.action" } }),
            new("ModelId", "string", new() { { MappingConsts.Path, "$.modelId" } }),
        };
        if (trackLastUpdatedBy)
        {
            mappings.Add(
                new("UpdatedBy", "string", new() { { MappingConsts.Path, "$.updatedBy" } })
            );
        }
        return mappings;
    }

    internal static List<ColumnMapping> BuildRelationshipLifecycleEventMappings(bool trackLastUpdatedBy)
    {
        var mappings = new List<ColumnMapping>
        {
            new("TimeStamp", "datetime", new() { { MappingConsts.Path, "$.timeStamp" } }),
            new("ServiceId", "string", new() { { MappingConsts.Path, "$.serviceId" } }),
            new("RelationshipId", "string", new() { { MappingConsts.Path, "$.relationshipId" } }),
            new("Action", "string", new() { { MappingConsts.Path, "$.action" } }),
            new("Name", "string", new() { { MappingConsts.Path, "$.name" } }),
            new("Source", "string", new() { { MappingConsts.Path, "$.source" } }),
            new("Target", "string", new() { { MappingConsts.Path, "$.target" } }),
        };
        if (trackLastUpdatedBy)
        {
            mappings.Add(
                new("UpdatedBy", "string", new() { { MappingConsts.Path, "$.updatedBy" } })
            );
        }
        return mappings;
    }

    internal static List<ColumnMapping> BuildTelemetryEventMappings() =>
    [
        new("TimeStamp", "datetime", new() { { MappingConsts.Path, "$.timeStamp" } }),
        new("SourceTimeStamp", "datetime", new() { { MappingConsts.Path, "$.sourceTimeStamp" } }),
        new("ServiceId", "string", new() { { MappingConsts.Path, "$.serviceId" } }),
        new("Id", "string", new() { { MappingConsts.Path, "$.id" } }),
        new("ComponentName", "string", new() { { MappingConsts.Path, "$.componentName" } }),
        new("MessageId", "string", new() { { MappingConsts.Path, "$.messageId" } }),
        new("ModelId", "string", new() { { MappingConsts.Path, "$.modelId" } }),
        new("Payload", "dynamic", new() { { MappingConsts.Path, "$.payload" } }),
    ];

    public void Dispose()
    {
        _ingestClient.Dispose();
        GC.SuppressFinalize(this);
    }
}
