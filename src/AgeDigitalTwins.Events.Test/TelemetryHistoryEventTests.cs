using System.Text.Json.Nodes;
using AgeDigitalTwins.Events.Abstractions;
using AgeDigitalTwins.Events.Core.Events;
using CloudNative.CloudEvents;

namespace AgeDigitalTwins.Events.Test;

public class TelemetryHistoryEventTests
{
    private static readonly DateTimeOffset SentAt = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static CloudEvent CreateEvent(JsonNode? data, string? subject = "sensor-1") =>
        new()
        {
            Id = "msg-1",
            Type = CloudEventFactory.DefaultTelemetryEventType,
            Source = new Uri("http://localhost/graph"),
            Time = SentAt,
            Subject = subject,
            DataSchema = new Uri("dtmi:com:example:Sensor;1"),
            Data = data,
        };

    [Fact]
    public void CreateBody_TwinTelemetry_FlattensEnvelopeAndKeepsPayloadVerbatim()
    {
        JsonObject payload =
            new()
            {
                ["temperature"] = 23.5,
                ["nested"] = new JsonObject { ["unit"] = "C" },
            };

        var body = TelemetryHistoryEvent.CreateBody(CreateEvent(payload));

        Assert.NotNull(body);
        Assert.Equal("sensor-1", body["id"]?.ToString());
        Assert.Null(body["componentName"]);
        Assert.Equal("msg-1", body["messageId"]?.ToString());
        Assert.Equal("http://localhost/graph", body["serviceId"]?.ToString());
        Assert.Equal("dtmi:com:example:Sensor;1", body["modelId"]?.ToString());
        Assert.Equal(SentAt, body["timeStamp"]?.GetValue<DateTimeOffset>());
        Assert.Null(body["sourceTimeStamp"]);
        Assert.Equal("23.5", body["payload"]?["temperature"]?.ToString());
        Assert.Equal("C", body["payload"]?["nested"]?["unit"]?.ToString());
    }

    [Fact]
    public void CreateBody_ComponentTelemetry_SetsIdToTwinAndComponentNameFromSubject()
    {
        var body = TelemetryHistoryEvent.CreateBody(
            CreateEvent(
                new JsonObject { ["fanSpeed"] = 75 },
                "building-floor-2/components/hvac-system"
            )
        );

        Assert.NotNull(body);
        Assert.Equal("building-floor-2", body["id"]?.ToString());
        Assert.Equal("hvac-system", body["componentName"]?.ToString());
    }

    [Fact]
    public void CreateBody_WithPayloadTimestamp_FillsSourceTimeStamp()
    {
        var body = TelemetryHistoryEvent.CreateBody(
            CreateEvent(new JsonObject { ["timestamp"] = "2026-12-11T09:16:11Z" })
        );

        Assert.NotNull(body);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 11, 9, 16, 11, TimeSpan.Zero),
            body["sourceTimeStamp"]?.GetValue<DateTimeOffset>()
        );
    }

    [Fact]
    public void CreateBody_WithoutData_ReturnsNull()
    {
        Assert.Null(TelemetryHistoryEvent.CreateBody(CreateEvent(null)));
    }

    [Fact]
    public void WithTelemetryMapping_KeepsTelemetryWhenCustomMappingOmitsIt()
    {
        var mappings = TelemetryHistoryEvent.WithTelemetryMapping(
            new Dictionary<SinkEventType, string>
            {
                [SinkEventType.PropertyEvent] = "custom.property.event",
            }
        );

        Assert.Equal(2, mappings.Count);
        Assert.Equal(
            CloudEventFactory.DefaultTelemetryEventType,
            mappings[SinkEventType.Telemetry]
        );
    }
}
