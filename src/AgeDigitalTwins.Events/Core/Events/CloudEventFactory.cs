using System.Text.Json.Nodes;
using AgeDigitalTwins.Events.Abstractions;
using AgeDigitalTwins.Models;
using CloudNative.CloudEvents;
using Json.More;
using Json.Patch;

namespace AgeDigitalTwins.Events.Core.Events;

public static class CloudEventFactory
{
    public const string DefaultTelemetryEventType = "Konnektr.IoT.Telemetry";

    // Default CloudEvent type mappings for EventNotification
    public static readonly Dictionary<SinkEventType, string> DefaultEventNotificationTypeMapping =
        new()
        {
            { SinkEventType.TwinCreate, "Konnektr.Graph.Twin.Create" },
            { SinkEventType.TwinUpdate, "Konnektr.Graph.Twin.Update" },
            { SinkEventType.TwinDelete, "Konnektr.Graph.Twin.Delete" },
            { SinkEventType.RelationshipCreate, "Konnektr.Graph.Relationship.Create" },
            { SinkEventType.RelationshipUpdate, "Konnektr.Graph.Relationship.Update" },
            { SinkEventType.RelationshipDelete, "Konnektr.Graph.Relationship.Delete" },
            { SinkEventType.Telemetry, DefaultTelemetryEventType },
        };

    // Default CloudEvent type mappings for DataHistory. Telemetry is included so the
    // history sinks recognise a Telemetry route; it is still routed only when that route
    // is configured.
    public static readonly Dictionary<SinkEventType, string> DefaultDataHistoryTypeMapping =
        new()
        {
            { SinkEventType.PropertyEvent, "Konnektr.Graph.Property.Event" },
            { SinkEventType.TwinLifecycle, "Konnektr.Graph.Twin.Lifecycle" },
            { SinkEventType.RelationshipLifecycle, "Konnektr.Graph.Relationship.Lifecycle" },
            { SinkEventType.Telemetry, DefaultTelemetryEventType },
        };

    #region EventNotification

    public static List<CloudEvent> CreateEventNotificationEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string>? typeMapping = null
    )
    {
        var mapping = typeMapping ?? DefaultEventNotificationTypeMapping;
        return eventData.EventType switch
        {
            EventType.TwinCreate => CreateDigitalTwinLifecycleNotificationEvents(
                eventData,
                source,
                mapping
            ),
            EventType.TwinUpdate => CreateDigitalTwinChangeNotificationEvents(
                eventData,
                source,
                mapping
            ),
            EventType.TwinDelete => CreateDigitalTwinLifecycleNotificationEvents(
                eventData,
                source,
                mapping
            ),
            EventType.RelationshipCreate => CreateRelationshipLifecycleNotificationEvents(
                eventData,
                source,
                mapping
            ),
            EventType.RelationshipUpdate => CreateRelationshipChangeNotificationEvents(
                eventData,
                source,
                mapping
            ),
            EventType.RelationshipDelete => CreateRelationshipLifecycleNotificationEvents(
                eventData,
                source,
                mapping
            ),
            _ => throw new ArgumentException(
                "EventType must be TwinCreate, TwinUpdate, TwinDelete, RelationshipCreate, RelationshipUpdate, or RelationshipDelete",
                nameof(eventData)
            ),
        };
    }

    public static List<CloudEvent> CreateDigitalTwinChangeNotificationEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping
    )
    {
        if (
            eventData == null
            || eventData.EventType != EventType.TwinUpdate
            || eventData.NewValue == null
            || eventData.OldValue == null
        )
        {
            throw new ArgumentNullException(nameof(eventData));
        }
        if (
            !eventData.NewValue.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.DigitalTwinId, out JsonNode? twinIdNode)
            || twinIdNode == null
        )
        {
            throw new ArgumentException(
                "NewValue must contain a $dtId property",
                nameof(eventData)
            );
        }
        JsonPatch jsonPatch = eventData.OldValue.CreatePatch(eventData.NewValue);
        JsonPatch enhancedPatch = EnhancePatchWithSameValueUpdates(jsonPatch, eventData);
        JsonObject body =
            new()
            {
                ["modelId"] = eventData.NewValue[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.DeepClone(),
                ["patch"] = JsonNode.Parse(enhancedPatch.ToJsonDocument().RootElement.GetRawText()),
            };
        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = typeMapping.TryGetValue(SinkEventType.TwinUpdate, out var t)
                    ? t
                    : DefaultEventNotificationTypeMapping[SinkEventType.TwinUpdate],
                DataContentType = "application/json",
                Subject = twinIdNode.ToString(),
                Time = eventData.Timestamp,
            };
        return [cloudEvent];
    }

    public static List<CloudEvent> CreateDigitalTwinLifecycleNotificationEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);

        JsonObject body;
        string type;
        if (eventData.EventType == EventType.TwinCreate)
        {
            if (eventData.NewValue == null)
            {
                throw new ArgumentException(
                    "NewValue cannot be null for TwinCreate event",
                    nameof(eventData)
                );
            }
            body = eventData.NewValue;
            type = typeMapping.TryGetValue(SinkEventType.TwinCreate, out var t)
                ? t
                : DefaultEventNotificationTypeMapping[SinkEventType.TwinCreate];
        }
        else if (eventData.EventType == EventType.TwinDelete)
        {
            if (eventData.OldValue == null)
            {
                throw new ArgumentException(
                    "OldValue cannot be null for TwinDelete event",
                    nameof(eventData)
                );
            }
            body = eventData.OldValue;
            type = typeMapping.TryGetValue(SinkEventType.TwinDelete, out var t)
                ? t
                : DefaultEventNotificationTypeMapping[SinkEventType.TwinDelete];
        }
        else
        {
            throw new ArgumentException(
                "EventType must be TwinCreate or TwinDelete",
                nameof(eventData)
            );
        }

        if (!body.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.DigitalTwinId, out JsonNode? twinIdNode) || twinIdNode == null)
        {
            throw new ArgumentException(
                "NewValue must contain a $dtId property",
                nameof(eventData)
            );
        }

        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = type,
                DataContentType = "application/json",
                Subject = twinIdNode.ToString(),
                Time = eventData.Timestamp,
            };

        return [cloudEvent];
    }

    public static List<CloudEvent> CreateRelationshipChangeNotificationEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping
    )
    {
        if (
            eventData == null
            || eventData.EventType != EventType.RelationshipUpdate
            || eventData.NewValue == null
            || eventData.OldValue == null
        )
        {
            throw new ArgumentNullException(nameof(eventData));
        }
        if (
            !eventData.NewValue.TryGetPropertyValue(
                DigitalTwinsJsonPropertyNames.RelationshipId,
                out JsonNode? relationshipIdNode
            )
            || relationshipIdNode == null
        )
        {
            throw new ArgumentException(
                "NewValue must contain a $relationshipId property",
                nameof(eventData)
            );
        }

        if (
            !eventData.NewValue.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.RelationshipSourceId, out JsonNode? twinIdNode)
            || twinIdNode == null
        )
        {
            throw new ArgumentException(
                "NewValue must contain a $sourceId property",
                nameof(eventData)
            );
        }
        JsonPatch jsonPatch = eventData.OldValue.CreatePatch(eventData.NewValue);
        JsonObject body =
            new()
            {
                ["modelId"] = eventData.NewValue[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.DeepClone(),
                ["patch"] = JsonNode.Parse(jsonPatch.ToJsonDocument().RootElement.GetRawText()),
            };
        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = typeMapping.TryGetValue(SinkEventType.RelationshipUpdate, out var t)
                    ? t
                    : DefaultEventNotificationTypeMapping[SinkEventType.RelationshipUpdate],
                DataContentType = "application/json",
                Subject = $"{twinIdNode}/relationships/{relationshipIdNode}",
                Time = eventData.Timestamp,
            };

        return [cloudEvent];
    }

    public static List<CloudEvent> CreateRelationshipLifecycleNotificationEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);

        JsonObject body;
        string type;
        if (eventData.EventType == EventType.RelationshipCreate)
        {
            if (eventData.NewValue == null)
            {
                throw new ArgumentException(
                    "NewValue cannot be null for RelationshipCreate event",
                    nameof(eventData)
                );
            }
            body = eventData.NewValue;
            type = typeMapping.TryGetValue(SinkEventType.RelationshipCreate, out var t)
                ? t
                : DefaultEventNotificationTypeMapping[SinkEventType.RelationshipCreate];
        }
        else if (eventData.EventType == EventType.RelationshipDelete)
        {
            if (eventData.OldValue == null)
            {
                throw new ArgumentException(
                    "OldValue cannot be null for RelationshipDelete event",
                    nameof(eventData)
                );
            }
            body = eventData.OldValue;
            type = typeMapping.TryGetValue(SinkEventType.RelationshipDelete, out var t)
                ? t
                : DefaultEventNotificationTypeMapping[SinkEventType.RelationshipDelete];
        }
        else
        {
            throw new ArgumentException(
                "EventType must be RelationshipCreate or RelationshipDelete",
                nameof(eventData)
            );
        }

        if (
            !body.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.RelationshipId, out JsonNode? relationshipIdNode)
            || relationshipIdNode == null
        )
        {
            throw new ArgumentException(
                "NewValue must contain a $relationshipId property",
                nameof(eventData)
            );
        }

        if (!body.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.RelationshipSourceId, out JsonNode? twinIdNode) || twinIdNode == null)
        {
            throw new ArgumentException(
                "NewValue must contain a $sourceId property",
                nameof(eventData)
            );
        }

        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = type,
                DataContentType = "application/json",
                Subject = $"{twinIdNode}/relationships/{relationshipIdNode}",
                Time = eventData.Timestamp,
            };

        return [cloudEvent];
    }

    #endregion

    #region DataHistory

    public static List<CloudEvent> CreateDataHistoryEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string>? typeMapping = null,
        bool trackLastUpdatedBy = false,
        bool emitPropertyEventsOnDelete = false
    )
    {
        var mapping = typeMapping ?? DefaultDataHistoryTypeMapping;
        return eventData.EventType switch
        {
            // ADT emits only the lifecycle Delete, so the property Delete events are an
            // opt-in extension: with the flag off the emitted stream stays byte-identical.
            EventType.TwinDelete when emitPropertyEventsOnDelete =>
            [
                .. CreateTwinLifeCycleEvents(eventData, source, mapping, trackLastUpdatedBy),
                .. CreatePropertyDeleteEvents(eventData, source, mapping, trackLastUpdatedBy),
            ],
            EventType.RelationshipDelete when emitPropertyEventsOnDelete =>
            [
                .. CreateRelationshipLifeCycleEvents(
                    eventData,
                    source,
                    mapping,
                    trackLastUpdatedBy
                ),
                .. CreatePropertyDeleteEvents(eventData, source, mapping, trackLastUpdatedBy),
            ],
            EventType.TwinCreate or EventType.TwinDelete => CreateTwinLifeCycleEvents(
                eventData,
                source,
                mapping,
                trackLastUpdatedBy
            ),
            EventType.RelationshipCreate or EventType.RelationshipDelete =>
                CreateRelationshipLifeCycleEvents(eventData, source, mapping, trackLastUpdatedBy),
            EventType.TwinUpdate or EventType.RelationshipUpdate => CreatePropertyEvents(
                eventData,
                source,
                mapping,
                trackLastUpdatedBy
            ),
            _ => throw new ArgumentException(
                "EventType must be TwinCreate, TwinUpdate, TwinDelete, RelationshipCreate, RelationshipUpdate, or RelationshipDelete",
                nameof(eventData)
            ),
        };
    }

    /// <summary>
    /// True when a replication row carried a usable property image, i.e. the table has
    /// <c>REPLICA IDENTITY FULL</c> and <c>OldValue</c> is the entity's last committed state.
    /// </summary>
    /// <remarks>
    /// A row with no identity key means the replica image was not available (the publication
    /// row carried only the identity columns); that is worth a warning. A complete image whose
    /// only keys are system keys is a legitimate entity without properties and is not.
    /// </remarks>
    public static bool HasReplicaPropertyImage(JsonObject? value) =>
        value is { Count: > 0 }
        && (
            value.ContainsKey(DigitalTwinsJsonPropertyNames.DigitalTwinId)
            || value.ContainsKey(DigitalTwinsJsonPropertyNames.RelationshipId)
        );

    /// <summary>
    /// Synthesizes one property <c>Delete</c> event per top-level property of a deleted twin or
    /// relationship, so the property series terminates instead of stopping at the last
    /// <c>Update</c> (see GH #129).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The source is <see cref="EventData.OldValue"/> — the replication row's property image — which
    /// carries the values the entity had immediately before the delete transaction. Every synthesized
    /// row therefore shares the delete transaction's <see cref="EventData.Timestamp"/>, which is what
    /// makes a later re-create of the same id win in a latest-per-<c>(Id, Key)</c> reconstruction.
    /// </para>
    /// <para>
    /// System keys (<c>$dtId</c>, <c>$metadata</c>, <c>$etag</c>, <c>$relationshipId</c>, …) are not
    /// properties and produce no event. An empty or missing image emits nothing — never a null-valued
    /// <c>Delete</c> row, which would be indistinguishable from a real value change.
    /// </para>
    /// </remarks>
    public static List<CloudEvent> CreatePropertyDeleteEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        bool trackLastUpdatedBy = false
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(typeMapping);
        List<CloudEvent> cloudEvents = [];

        JsonObject? oldValue = eventData.OldValue;
        if (!HasReplicaPropertyImage(oldValue))
        {
            return cloudEvents;
        }

        string? id =
            oldValue![DigitalTwinsJsonPropertyNames.DigitalTwinId]?.ToString()
            ?? oldValue[DigitalTwinsJsonPropertyNames.RelationshipSourceId]?.ToString();
        if (string.IsNullOrEmpty(id))
        {
            return cloudEvents;
        }

        string? modelId = oldValue[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]
            ?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString();
        string? relationshipId = oldValue[DigitalTwinsJsonPropertyNames.RelationshipId]?.ToString();
        string? relationshipTarget = oldValue[DigitalTwinsJsonPropertyNames.RelationshipTargetId]
            ?.ToString();
        // The twin/relationship-level entry names the caller that performed the deleting write.
        // The per-property $metadata.<property>.lastUpdatedBy entry is not refreshed by a delete,
        // so it would still name the previous writer (GH #127).
        string? updatedBy = trackLastUpdatedBy ? GetTwinLevelLastUpdatedBy(oldValue) : null;

        var type = typeMapping.TryGetValue(SinkEventType.PropertyEvent, out var t)
            ? t
            : DefaultDataHistoryTypeMapping[SinkEventType.PropertyEvent];

        foreach (var (key, value) in oldValue)
        {
            if (key.StartsWith('$'))
            {
                continue;
            }

            JsonObject body =
                new()
                {
                    ["timeStamp"] = eventData.Timestamp,
                    ["serviceId"] = source.ToString(),
                    ["id"] = id,
                    ["modelId"] = modelId,
                    ["key"] = key,
                    ["value"] = value?.DeepClone(),
                    ["relationshipId"] = relationshipId,
                    ["relationshipTarget"] = relationshipTarget,
                    ["action"] = "Delete",
                };
            if (updatedBy != null)
            {
                body["updatedBy"] = updatedBy;
            }

            cloudEvents.Add(
                new CloudEvent
                {
                    Id = Guid.NewGuid().ToString(),
                    Source = source,
                    Data = body,
                    Type = type,
                    DataContentType = "application/json",
                    Subject = string.IsNullOrEmpty(relationshipId)
                        ? $"{id}"
                        : $"{id}/relationships/{relationshipId}",
                    Time = eventData.Timestamp,
                }
            );
        }

        return cloudEvents;
    }

    public static List<CloudEvent> CreateTwinLifeCycleEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        bool trackLastUpdatedBy = false
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);
        List<CloudEvent> cloudEvents = [];
        JsonObject body =
            new()
            {
                ["twinId"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinId]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.DigitalTwinId]?.ToString(),
                ["action"] = eventData.EventType switch
                {
                    EventType.TwinCreate => "Create",
                    EventType.TwinDelete => "Delete",
                    _ => "unknown",
                },
                ["timeStamp"] = eventData.Timestamp,
                ["serviceId"] = source.ToString(),
                ["modelId"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString(),
            };
        if (trackLastUpdatedBy)
        {
            var lastUpdatedBy = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy]?.ToString()
                ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy]?.ToString();
            if (lastUpdatedBy != null)
            {
                body["updatedBy"] = lastUpdatedBy;
            }
        }
        var type = typeMapping.TryGetValue(SinkEventType.TwinLifecycle, out var t)
            ? t
            : DefaultDataHistoryTypeMapping[SinkEventType.TwinLifecycle];
        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = type,
                DataContentType = "application/json",
                Subject = body["twinId"]?.ToString(),
                Time = eventData.Timestamp,
            };
        cloudEvents.Add(cloudEvent);
        cloudEvents.AddRange(CreateCloudEventsFromPatch(eventData, source, typeMapping, trackLastUpdatedBy));
        return cloudEvents;
    }

    public static List<CloudEvent> CreateRelationshipLifeCycleEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        bool trackLastUpdatedBy = false
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);
        List<CloudEvent> cloudEvents = [];
        JsonObject body =
            new()
            {
                ["relationshipId"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipId]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.RelationshipId]?.ToString(),
                ["action"] = eventData.EventType switch
                {
                    EventType.RelationshipCreate => "Create",
                    EventType.RelationshipDelete => "Delete",
                    _ => "unknown",
                },
                ["timeStamp"] = eventData.Timestamp,
                ["serviceId"] = source.ToString(),
                ["name"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipName]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.RelationshipName]?.ToString(),
                ["source"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipSourceId]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.RelationshipSourceId]?.ToString(),
                ["target"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipTargetId]?.ToString()
                    ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.RelationshipTargetId]?.ToString(),
            };
        if (trackLastUpdatedBy)
        {
            var lastUpdatedBy = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy]?.ToString()
                ?? eventData.OldValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy]?.ToString();
            if (lastUpdatedBy != null)
            {
                body["updatedBy"] = lastUpdatedBy;
            }
        }
        var type = typeMapping.TryGetValue(SinkEventType.RelationshipLifecycle, out var t)
            ? t
            : DefaultDataHistoryTypeMapping[SinkEventType.RelationshipLifecycle];
        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = type,
                DataContentType = "application/json",
                Subject = $"{body["source"]}/relationships/{body["relationshipId"]}",
                Time = eventData.Timestamp,
            };
        cloudEvents.Add(cloudEvent);
        cloudEvents.AddRange(CreateCloudEventsFromPatch(eventData, source, typeMapping, trackLastUpdatedBy));
        return cloudEvents;
    }

    public static List<CloudEvent> CreatePropertyEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        bool trackLastUpdatedBy = false
    )
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (
            eventData == null
            || (
                eventData.EventType != EventType.TwinUpdate
                && eventData.EventType != EventType.RelationshipUpdate
            )
            || eventData.NewValue == null
            || eventData.OldValue == null
        )
        {
            throw new ArgumentNullException(nameof(eventData));
        }
        List<CloudEvent> cloudEvents = [];
        // Data model changes should also generate lifecycle events, not only property events.
        // Generate this additional lifecycle event here if the model changed.
        if (
            eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString()
            != eventData.OldValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString()
        )
        {
            JsonObject body =
                new()
                {
                    ["twinId"] = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinId]?.ToString(),
                    ["action"] = "Update",
                    ["timeStamp"] = eventData.Timestamp,
                    ["serviceId"] = source.ToString(),
                    ["modelId"] = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString(),
                };
            if (trackLastUpdatedBy)
            {
                var lastUpdatedBy = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy]?.ToString();
                if (lastUpdatedBy != null)
                {
                    body["updatedBy"] = lastUpdatedBy;
                }
            }
            var type = typeMapping.TryGetValue(SinkEventType.TwinLifecycle, out var t)
                ? t
                : DefaultDataHistoryTypeMapping[SinkEventType.TwinLifecycle];
            CloudEvent cloudEvent =
                new()
                {
                    Id = Guid.NewGuid().ToString(),
                    Source = source,
                    Data = body,
                    Type = type,
                    DataContentType = "application/json",
                    Subject = body["twinId"]?.ToString(),
                    Time = eventData.Timestamp,
                };
            cloudEvents.Add(cloudEvent);
        }
        // Now create property events for each changed property
        cloudEvents.AddRange(CreateCloudEventsFromPatch(eventData, source, typeMapping, trackLastUpdatedBy));
        return cloudEvents;
    }

    private static List<CloudEvent> CreateCloudEventsFromPatch(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        bool trackLastUpdatedBy = false
    )
    {
        JsonPatch jsonPatch = eventData.OldValue.CreatePatch(eventData.NewValue);
        JsonPatch enhancedPatch = EnhancePatchWithSameValueUpdates(jsonPatch, eventData);
        List<CloudEvent> cloudEvents = [];

        // First pass: process normal patch operations
        foreach (PatchOperation op in enhancedPatch.Operations)
        {
            if (op.Path.SegmentCount == 0 && op.Value == null)
            {
                // Skip empty operations
                continue;
            }

            string key = op.Path.ToString().Trim('/').Replace("/", "_");

            // Skip system properties that start with $
            if (key.StartsWith('$'))
            {
                continue;
            }

            CreatePropertyCloudEvent(
                key,
                op.Value,
                op.Op,
                eventData,
                source,
                typeMapping,
                jsonPatch,
                cloudEvents,
                trackLastUpdatedBy
            );
        }

        return cloudEvents;
    }

    private static void CreatePropertyCloudEvent(
        string key,
        JsonNode? value,
        OperationType operationType,
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string> typeMapping,
        JsonPatch jsonPatch,
        List<CloudEvent> cloudEvents,
        bool trackLastUpdatedBy = false
    )
    {
        JsonObject body =
            new()
            {
                ["timeStamp"] = eventData.Timestamp,
                ["serviceId"] = source.ToString(),
                ["id"] =
                    eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinId]?.ToString()
                    ?? eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipSourceId]?.ToString(),
                ["modelId"] = eventData.NewValue?[DigitalTwinsJsonPropertyNames.DigitalTwinMetadata]?[DigitalTwinsJsonPropertyNames.MetadataModel]?.ToString(),
                ["key"] = key.Replace("/", "_"),
                ["value"] = value?.DeepClone(),
                ["relationshipTarget"] = eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipTargetId]?.ToString(),
                ["relationshipId"] = eventData.NewValue?[DigitalTwinsJsonPropertyNames.RelationshipId]?.ToString(),
                ["action"] = operationType switch
                {
                    OperationType.Add => "Create",
                    OperationType.Remove => "Delete",
                    OperationType.Replace => "Update",
                    _ => "unknown",
                },
            };

        string metadataKeyPath = $"/{DigitalTwinsJsonPropertyNames.DigitalTwinMetadata}/{key.Replace("_", "/")}/";

        var sourceTimeValue = GetPatchMetadataValue(jsonPatch, metadataKeyPath, DigitalTwinsJsonPropertyNames.MetadataPropertySourceTime);
        if (sourceTimeValue != null)
        {
            body["sourceTimeStamp"] = sourceTimeValue;
        }

        if (trackLastUpdatedBy)
        {
            var lastUpdatedByValue = GetPropertyEventUpdatedBy(
                jsonPatch,
                metadataKeyPath,
                operationType,
                eventData
            );
            if (lastUpdatedByValue != null)
            {
                body["updatedBy"] = lastUpdatedByValue;
            }
        }

        var type = typeMapping.TryGetValue(SinkEventType.PropertyEvent, out var t)
            ? t
            : DefaultDataHistoryTypeMapping[SinkEventType.PropertyEvent];
        CloudEvent cloudEvent =
            new()
            {
                Id = Guid.NewGuid().ToString(),
                Source = source,
                Data = body,
                Type = type,
                DataContentType = "application/json",
                Subject = string.IsNullOrEmpty(body["relationshipId"]?.ToString())
                    ? $"{body["id"]}"
                    : $"{body["id"]}/relationships/{body["relationshipId"]}",
                Time = eventData.Timestamp,
            };
        cloudEvents.Add(cloudEvent);
    }

    #endregion

    #region Utility Methods

    private static JsonPatch EnhancePatchWithSameValueUpdates(
        JsonPatch originalPatch,
        EventData eventData
    )
    {
        // Track which properties have explicit operations
        HashSet<string> propertiesWithOperations = new();

        // Collect all non-metadata operations
        foreach (PatchOperation op in originalPatch.Operations)
        {
            if (op.Path.SegmentCount > 0 && op.Path[0] == DigitalTwinsJsonPropertyNames.DigitalTwinMetadata)
            {
                continue;
            }
            if (op.Path.SegmentCount > 0)
            {
                propertiesWithOperations.Add(op.Path[0].ToString());
            }
        }

        // Find same-value updates and create additional operations
        List<PatchOperation> additionalOperations = new();
        foreach (PatchOperation op in originalPatch.Operations)
        {
            if (op.Path.SegmentCount > 0 && op.Path[0] == DigitalTwinsJsonPropertyNames.DigitalTwinMetadata)
            {
                // Check if this is a lastUpdateTime change for a property that doesn't have an explicit operation
                if (op.Path.SegmentCount >= 3 && op.Path[2] == DigitalTwinsJsonPropertyNames.MetadataPropertyLastUpdateTime)
                {
                    var propertyName = op.Path[1].ToString();
                    if (!propertiesWithOperations.Contains(propertyName))
                    {
                        // This property was updated with the same value - create a replace operation
                        var propertyValue = eventData.NewValue?[propertyName];
                        if (propertyValue != null)
                        {
                            additionalOperations.Add(
                                PatchOperation.Replace(
                                    Json.Pointer.JsonPointer.Parse($"/{propertyName}"),
                                    propertyValue
                                )
                            );
                        }
                    }
                }
            }
        }

        // If we have additional operations, create a new patch with them
        if (additionalOperations.Count > 0)
        {
            var allOperations = originalPatch
                .Operations.Where(op => op.Path[0] != DigitalTwinsJsonPropertyNames.DigitalTwinETag && op.Path[0] != DigitalTwinsJsonPropertyNames.DigitalTwinId)
                .Concat(additionalOperations);
            return new JsonPatch(allOperations);
        }

        return originalPatch;
    }

    /// <summary>
    /// Resolves the identity recorded in a property event's <c>updatedBy</c> field.
    /// </summary>
    /// <remarks>
    /// Order of preference:
    /// <list type="number">
    /// <item>the value the JSON Patch actually changed (per-property entry or bundled
    /// <c>$metadata/&lt;property&gt;</c> object) — this is the write that produced the event;</item>
    /// <item>for a property <c>Remove</c>, the twin/relationship-level
    /// <c>$metadata.$lastUpdatedBy</c> — a delete never refreshes
    /// <c>$metadata.&lt;property&gt;</c>, so that entry is either missing or still names the
    /// PREVIOUS writer and must not be used;</item>
    /// <item>otherwise the per-property value already present in <c>NewValue</c> — a same-user
    /// re-update leaves the value unchanged, so it never appears in the patch.</item>
    /// </list>
    /// </remarks>
    private static string? GetPropertyEventUpdatedBy(
        JsonPatch jsonPatch,
        string metadataKeyPath,
        OperationType operationType,
        EventData eventData
    )
    {
        var patchedValue = GetPatchMetadataValue(
            jsonPatch,
            metadataKeyPath,
            DigitalTwinsJsonPropertyNames.MetadataPropertyLastUpdatedBy
        );
        if (patchedValue != null)
        {
            return patchedValue.ToString();
        }

        if (eventData.NewValue == null)
        {
            return null;
        }

        if (operationType == OperationType.Remove)
        {
            return GetTwinLevelLastUpdatedBy(eventData.NewValue);
        }

        var propertyName = metadataKeyPath.TrimEnd('/').Split('/').Last();
        if (
            eventData.NewValue.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.DigitalTwinMetadata, out var metaNode)
            && metaNode is JsonObject metadata
            && metadata.TryGetPropertyValue(propertyName, out var propMetaNode)
            && propMetaNode is JsonObject propertyMetadata
            && propertyMetadata.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.MetadataPropertyLastUpdatedBy, out var fallbackVal)
        )
        {
            return fallbackVal?.ToString();
        }

        return null;
    }

    private static string? GetTwinLevelLastUpdatedBy(JsonObject value)
    {
        if (
            value.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.DigitalTwinMetadata, out var metaNode)
            && metaNode is JsonObject metadata
            && metadata.TryGetPropertyValue(DigitalTwinsJsonPropertyNames.MetadataLastUpdatedBy, out var lastUpdatedBy)
        )
        {
            return lastUpdatedBy?.ToString();
        }

        return null;
    }

    private static JsonNode? GetPatchMetadataValue(JsonPatch jsonPatch, string basePath, string propertyName)
    {
        var exactPath = $"{basePath}{propertyName}";
        PatchOperation? operation = jsonPatch.Operations.FirstOrDefault(o =>
            o.Path.ToString() == exactPath
        );
        if (operation != null)
        {
            return operation.Value?.DeepClone();
        }

        var parentPath = basePath.TrimEnd('/');
        operation = jsonPatch.Operations.FirstOrDefault(o =>
            o.Path.ToString() == parentPath
        );
        if (operation?.Value is JsonObject obj && obj.TryGetPropertyValue(propertyName, out var val))
        {
            return val?.DeepClone();
        }

        var metadataPath = $"/{DigitalTwinsJsonPropertyNames.DigitalTwinMetadata}";
        operation = jsonPatch.Operations.FirstOrDefault(o =>
            o.Path.ToString() == metadataPath
        );
        if (operation?.Value is JsonObject metadataObj)
        {
            var propertyKey = basePath.TrimEnd('/').Split('/').Last();
            if (
                metadataObj.TryGetPropertyValue(propertyKey, out var propNode)
                && propNode is JsonObject propObj
                && propObj.TryGetPropertyValue(propertyName, out val)
            )
            {
                return val?.DeepClone();
            }
        }

        return null;
    }

    #endregion

    #region Telemetry

    public static List<CloudEvent> CreateTelemetryEvents(
        EventData eventData,
        Uri source,
        Dictionary<SinkEventType, string>? typeMapping = null
    )
    {
        var mapping =
            typeMapping
            ?? new Dictionary<SinkEventType, string>
            {
                { SinkEventType.Telemetry, DefaultTelemetryEventType },
            };

        if (eventData.EventType != EventType.Telemetry)
        {
            throw new ArgumentException(
                "EventType must be Telemetry for telemetry events",
                nameof(eventData)
            );
        }

        if (eventData.NewValue == null)
        {
            throw new ArgumentException(
                "NewValue cannot be null for telemetry events",
                nameof(eventData)
            );
        }

        var telemetryData = eventData.NewValue.AsObject();

        if (
            !telemetryData.TryGetPropertyValue("digitalTwinId", out var twinIdNode)
            || twinIdNode == null
        )
        {
            throw new ArgumentException(
                "Telemetry data must contain 'digitalTwinId' property",
                nameof(eventData)
            );
        }

        var twinId = twinIdNode.ToString();
        var messageId = telemetryData["messageId"]?.ToString() ?? Guid.NewGuid().ToString();
        var componentName = telemetryData["componentName"]?.ToString();
        var modelId = telemetryData["modelId"]?.ToString();

        // Create the subject based on whether this is component telemetry or not
        var subject = componentName != null ? $"{twinId}/components/{componentName}" : twinId;

        // Extract the actual telemetry payload
        JsonNode? telemetryPayload;
        if (
            telemetryData.TryGetPropertyValue("telemetry", out var telemetryNode)
            && telemetryNode != null
        )
        {
            // Use the telemetry property if it exists
            telemetryPayload = telemetryNode;
        }
        else
        {
            // Use the entire telemetry data as payload
            telemetryPayload = telemetryData;
        }

        // Create CloudEvent for telemetry
        var cloudEvent = new CloudEvent
        {
            Type = mapping.GetValueOrDefault(SinkEventType.Telemetry, DefaultTelemetryEventType),
            Source = source,
            Id = messageId,
            Time = eventData.Timestamp,
            DataContentType = "application/json",
            DataSchema = modelId != null ? new Uri(modelId) : null,
            Subject = subject,
            Data = telemetryPayload,
        };

        return new List<CloudEvent> { cloudEvent };
    }

    #endregion
}
