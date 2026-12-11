using System.Globalization;
using System.Text.Json.Nodes;
using AgeDigitalTwins.Events.Abstractions;
using CloudNative.CloudEvents;
using Json.More;

namespace AgeDigitalTwins.Events.Core.Events;

/// <summary>
/// Flattens a telemetry CloudEvent into one history row body for the data history sinks.
/// </summary>
/// <remarks>
/// A telemetry CloudEvent keeps the published payload as its data and carries the twin id,
/// component, message id and model in the envelope (subject, id, data schema). The wire format
/// is deliberately left alone — only history sinks enrich it, so Kafka/NATS/MQTT/webhook
/// consumers keep receiving the untouched CloudEvent.
/// </remarks>
public static class TelemetryHistoryEvent
{
    public const string PayloadPropertyName = "payload";
    public const string TwinIdPropertyName = "id";
    public const string ComponentNamePropertyName = "componentName";
    public const string MessageIdPropertyName = "messageId";
    public const string ModelIdPropertyName = "modelId";
    public const string TimeStampPropertyName = "timeStamp";
    public const string SourceTimeStampPropertyName = "sourceTimeStamp";
    public const string ServiceIdPropertyName = "serviceId";

    /// <summary>
    /// Returns the row body for one telemetry CloudEvent, or <see langword="null"/> when the
    /// event carries no data at all.
    /// </summary>
    public static JsonObject? CreateBody(CloudEvent cloudEvent)
    {
        ArgumentNullException.ThrowIfNull(cloudEvent);
        if (cloudEvent.Data is not JsonNode payload)
        {
            return null;
        }

        var (twinId, componentName) = ParseSubject(cloudEvent.Subject, payload);
        JsonObject body =
            new()
            {
                [TimeStampPropertyName] = cloudEvent.Time ?? DateTimeOffset.UtcNow,
                [ServiceIdPropertyName] = cloudEvent.Source?.ToString(),
                [TwinIdPropertyName] = twinId,
                [ComponentNamePropertyName] = componentName,
                [MessageIdPropertyName] = cloudEvent.Id,
                [ModelIdPropertyName] = cloudEvent.DataSchema?.ToString(),
                [PayloadPropertyName] = payload.DeepClone(),
            };

        var sourceTimeStamp = ParseSourceTimeStamp(payload);
        if (sourceTimeStamp is not null)
        {
            body[SourceTimeStampPropertyName] = sourceTimeStamp.Value;
        }

        return body;
    }

    /// <summary>
    /// Type mappings used by the history sinks always include telemetry, even when a
    /// deployment supplies its own mapping for the three property/lifecycle types.
    /// Routing — not the mapping — decides whether telemetry is archived.
    /// </summary>
    public static Dictionary<SinkEventType, string> WithTelemetryMapping(
        Dictionary<SinkEventType, string>? mappings
    )
    {
        var result =
            mappings is null
                ? new Dictionary<SinkEventType, string>(
                    CloudEventFactory.DefaultDataHistoryTypeMapping
                )
                : new Dictionary<SinkEventType, string>(mappings);
        result.TryAdd(SinkEventType.Telemetry, CloudEventFactory.DefaultTelemetryEventType);
        return result;
    }

    private static (string? TwinId, string? ComponentName) ParseSubject(
        string? subject,
        JsonNode payload
    )
    {
        const string separator = "/components/";
        if (!string.IsNullOrEmpty(subject))
        {
            var index = subject.IndexOf(separator, StringComparison.Ordinal);
            if (index < 0)
            {
                return (subject, null);
            }

            var component = subject[(index + separator.Length)..];
            return (subject[..index], string.IsNullOrEmpty(component) ? null : component);
        }

        // Fallback for producers that keep the identity in the payload instead of the subject.
        if (payload is JsonObject data)
        {
            return (
                data[TwinIdPropertyName]?.ToString() ?? data["digitalTwinId"]?.ToString(),
                data[ComponentNamePropertyName]?.ToString()
            );
        }

        return (null, null);
    }

    private static DateTimeOffset? ParseSourceTimeStamp(JsonNode payload)
    {
        if (payload is not JsonObject data)
        {
            return null;
        }

        var node = data["timestamp"] ?? data["sourceTimeStamp"];
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue(out DateTimeOffset timestamp))
            {
                return timestamp;
            }

            if (value.TryGetValue(out DateTime dateTime))
            {
                return dateTime.Kind == DateTimeKind.Unspecified
                    ? new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc))
                    : new DateTimeOffset(dateTime);
            }
        }

        return DateTimeOffset.TryParse(
            node.ToString(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsed
        )
            ? parsed
            : null;
    }
}
