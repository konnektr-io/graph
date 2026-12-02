using System.Text.Json;
using System.Text.Json.Serialization;
using AgeDigitalTwins.Events.Abstractions;
using AgeDigitalTwins.Events.Core.Events;
using CloudNative.CloudEvents;

namespace AgeDigitalTwins.Events.Core.Services;

/// <summary>
/// Shared event consumer that processes events from the shared queue
/// and forwards them to configured sinks based on routing rules.
/// </summary>
public class SharedEventConsumer
{
    private readonly IEventQueue _eventQueue;
    private readonly ILogger<SharedEventConsumer> _logger;
    private readonly Uri _sourceUri;
    private readonly Timer _batchTimer;
    private readonly int _batchSize;
    private readonly TimeSpan _batchInterval;
    private readonly bool _trackLastUpdatedBy;
    private readonly bool _emitPropertyEventsOnDelete;

    // Event processing metrics
    private long _totalEventsProcessed = 0;
    private DateTime _lastProcessedAt = DateTime.UtcNow;

    public SharedEventConsumer(
        IEventQueue eventQueue,
        ILogger<SharedEventConsumer> logger,
        Uri sourceUri,
        int batchSize = 100,
        TimeSpan? batchInterval = null,
        bool trackLastUpdatedBy = false,
        bool emitPropertyEventsOnDelete = false
    )
    {
        _eventQueue = eventQueue;
        _logger = logger;
        _sourceUri = sourceUri;
        _batchSize = batchSize;
        _batchInterval = batchInterval ?? TimeSpan.FromSeconds(5);
        _trackLastUpdatedBy = trackLastUpdatedBy;
        _emitPropertyEventsOnDelete = emitPropertyEventsOnDelete;

        // Set up batch processing timer
        _batchTimer = new Timer(TriggerBatchProcessing, null, _batchInterval, _batchInterval);
    }

    /// <summary>
    /// JSON serializer options for event processing
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };

    /// <summary>
    /// Gets the current queue depth (number of events waiting to be processed)
    /// </summary>
    public int QueueDepth => _eventQueue.Count;

    /// <summary>
    /// Gets the total number of events processed since startup
    /// </summary>
    public long TotalEventsProcessed => _totalEventsProcessed;

    /// <summary>
    /// Gets the total number of events enqueued since startup
    /// </summary>
    public long TotalEventsEnqueued => _eventQueue.TotalEnqueued;

    /// <summary>
    /// Gets when events were last processed
    /// </summary>
    public DateTime LastProcessedAt => _lastProcessedAt;

    /// <summary>
    /// Process events in batches and send to configured sinks
    /// </summary>
    public async Task ConsumeEventsAsync(
        List<IEventSink> eventSinks,
        List<EventRoute> eventRoutes,
        CancellationToken cancellationToken = default
    )
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(eventSinks, eventRoutes, cancellationToken);
                await Task.Delay(100, cancellationToken); // Small delay between batch checks
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing event batch");
                await Task.Delay(1000, cancellationToken); // Back off on error
            }
        }
    }

    /// <summary>
    /// Process a single batch of events
    /// </summary>
    private async Task ProcessBatchAsync(
        List<IEventSink> eventSinks,
        List<EventRoute> eventRoutes,
        CancellationToken cancellationToken = default
    )
    {
        var batch = _eventQueue.DequeueBatch(_batchSize);
        if (batch.Count == 0)
            return;

        _logger.LogDebug("Processing batch of {BatchSize} events", batch.Count);

        try
        {
            await ProcessEventDataBatchAsync(batch, eventSinks, eventRoutes, cancellationToken);

            Interlocked.Add(ref _totalEventsProcessed, batch.Count);
            _lastProcessedAt = DateTime.UtcNow;

            _logger.LogDebug("Successfully processed batch of {BatchSize} events", batch.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing event batch of {BatchSize} events", batch.Count);
            throw;
        }
    }

    /// <summary>
    /// Process a batch of event data and route to sinks
    /// </summary>
    private async Task ProcessEventDataBatchAsync(
        List<EventData> eventDataBatch,
        List<IEventSink> eventSinks,
        List<EventRoute> eventRoutes,
        CancellationToken cancellationToken = default
    )
    {
        // Group events by sink to optimize delivery
        var sinkEventGroups = new Dictionary<IEventSink, List<CloudEvent>>();

        foreach (var eventData in eventDataBatch)
        {
            // Isolate per-event failures: one malformed event must not drop the
            // whole batch (GH #108 — a partial relationship insert used to poison
            // every batch it landed in, hiding all other events with it).
            try
            {
                ProcessSingleEventData(eventData, eventSinks, eventRoutes, sinkEventGroups);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Skipping malformed event {EventType} for entity {EntityId} in table {TableName}; continuing with the rest of the batch",
                    eventData.EventType,
                    eventData.Id,
                    eventData.TableName
                );
            }
        }

        // Send batched events to each sink (in parallel, with individual error handling)
        var sinkTasks = sinkEventGroups.Select(async kvp =>
        {
            var sink = kvp.Key;
            var events = kvp.Value;

            try
            {
                _logger.LogDebug(
                    "Sending {EventCount} events to sink {SinkName}",
                    events.Count,
                    sink.Name
                );
                await sink.SendEventsAsync(events, cancellationToken);
                _logger.LogDebug(
                    "Successfully sent {EventCount} events to sink {SinkName}",
                    events.Count,
                    sink.Name
                );
                return (Sink: sink.Name, Success: true, Error: (Exception?)null);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to send {EventCount} events to sink {SinkName}. Other sinks will continue processing.",
                    events.Count,
                    sink.Name
                );
                // Don't throw - allow other sinks to continue processing
                return (Sink: sink.Name, Success: false, Error: ex);
            }
        });

        var results = await Task.WhenAll(sinkTasks);

        // Log summary of sink results
        var successCount = results.Count(r => r.Success);
        var failureCount = results.Count(r => !r.Success);

        if (failureCount > 0)
        {
            var failedSinks = string.Join(", ", results.Where(r => !r.Success).Select(r => r.Sink));
            _logger.LogWarning(
                "Batch processing completed with {SuccessCount} successful and {FailureCount} failed sinks. Failed: {FailedSinks}",
                successCount,
                failureCount,
                failedSinks
            );
        }
    }

    /// <summary>
    /// Route a single event to its sinks, collecting the generated cloud events
    /// per sink. Throws on malformed events; the caller isolates such failures
    /// per event so the rest of the batch still flows.
    /// </summary>
    private void ProcessSingleEventData(
        EventData eventData,
        List<IEventSink> eventSinks,
        List<EventRoute> eventRoutes,
        Dictionary<IEventSink, List<CloudEvent>> sinkEventGroups
    )
    {
        // Find matching routes for this event
        var matchingRoutes = eventRoutes.Where(route => ShouldRouteEvent(route, eventData)).ToList();

        foreach (var route in matchingRoutes)
        {
            // Find the sink for this route
            var sink = eventSinks.FirstOrDefault(s => s.Name == route.SinkName);
            if (sink == null)
            {
                _logger.LogWarning("Sink {SinkName} not found for event route", route.SinkName);
                continue;
            }

            // Generate cloud events for this route
            var cloudEvents = route.EventFormat switch
            {
                EventFormat.EventNotification => CloudEventFactory.CreateEventNotificationEvents(
                    eventData,
                    _sourceUri,
                    route.TypeMappings ?? []
                ),
                EventFormat.DataHistory => CreateDataHistoryEvents(eventData, route),
                EventFormat.Telemetry => CloudEventFactory.CreateTelemetryEvents(
                    eventData,
                    _sourceUri,
                    route.TypeMappings ?? []
                ),
                _ => throw new ArgumentException($"Unknown route event format: '{route.EventFormat}'"),
            };

            if (cloudEvents.Count == 0)
                continue;

            // Add events to the sink's batch
            if (!sinkEventGroups.TryGetValue(sink, out List<CloudEvent>? value))
            {
                value = [];
                sinkEventGroups[sink] = value;
            }

            value.AddRange(cloudEvents);
        }
    }

    /// <summary>
    /// Builds the Data History events for one route, warning when the opt-in property
    /// <c>Delete</c> events cannot be synthesized because the replication row carried no
    /// property image.
    /// </summary>
    private List<CloudEvent> CreateDataHistoryEvents(EventData eventData, EventRoute route)
    {
        if (
            _emitPropertyEventsOnDelete
            && eventData.EventType is EventType.TwinDelete or EventType.RelationshipDelete
            && !CloudEventFactory.HasReplicaPropertyImage(eventData.OldValue)
        )
        {
            // Without REPLICA IDENTITY FULL the row carries only the identity columns, so the
            // property values are unknown. Emitting nothing is the only safe choice: a
            // null-valued Delete row would be indistinguishable from a real value change.
            _logger.LogWarning(
                "Cannot emit property Delete events for {EventType} on {TableName} (row {EntityId}): "
                    + "the replication row carried no property image, is REPLICA IDENTITY FULL set on the table?",
                eventData.EventType,
                eventData.TableName,
                eventData.Id
            );
        }

        return CloudEventFactory.CreateDataHistoryEvents(
            eventData,
            _sourceUri,
            route.TypeMappings ?? [],
            _trackLastUpdatedBy,
            _emitPropertyEventsOnDelete
        );
    }

    /// <summary>
    /// Determine if an event should be routed based on the route configuration
    /// </summary>
    private static bool ShouldRouteEvent(EventRoute route, EventData eventData)
    {
        // Match events based on EventFormat and EventType
        if (route.EventFormat == null)
        {
            // If no format is specified, route all events
            return true;
        }

        return route.EventFormat switch
        {
            EventFormat.EventNotification => eventData.EventType
                is EventType.TwinCreate
                    or EventType.TwinUpdate
                    or EventType.TwinDelete
                    or EventType.RelationshipCreate
                    or EventType.RelationshipUpdate
                    or EventType.RelationshipDelete,

            EventFormat.DataHistory => eventData.EventType
                is EventType.TwinCreate
                    or EventType.TwinUpdate
                    or EventType.TwinDelete
                    or EventType.RelationshipCreate
                    or EventType.RelationshipUpdate
                    or EventType.RelationshipDelete,

            EventFormat.Telemetry => eventData.EventType is EventType.Telemetry,

            _ => false,
        };
    }

    /// <summary>
    /// Timer callback to trigger batch processing
    /// </summary>
    private void TriggerBatchProcessing(object? state)
    {
        // This method is called by the timer to ensure events are processed
        // even if the batch size threshold isn't reached
        // The actual processing happens in ConsumeEventsAsync
    }

    /// <summary>
    /// Dispose of resources
    /// </summary>
    public void Dispose()
    {
        _batchTimer?.Dispose();
    }
}
