using System.Text.Json.Nodes;
using AgeDigitalTwins.Events.Core.Events;
using AgeDigitalTwins.Events.Sinks.Postgres;
using CloudNative.CloudEvents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace AgeDigitalTwins.Events.Test;

/// <summary>
/// End-to-end check of the telemetry table against a real PostgreSQL server. Uses the same
/// connection string as the other integration tests, but a throwaway schema so it never
/// touches the graph's own tables.
/// </summary>
[Trait("Category", "Integration")]
public class PostgresTelemetrySinkIntegrationTests
{
    [Fact]
    public async Task TelemetryEvents_AreArchivedOnceWithVerbatimPayload()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json")
            .Build();
        var connectionString = configuration.GetConnectionString("agedb");
        Assert.False(string.IsNullOrEmpty(connectionString), "agedb connection string is required");

        var schema = "telemetry_test_" + Guid.NewGuid().ToString("N")[..8];
        var options = new PostgresSinkOptions
        {
            Name = "TelemetryHistory",
            ConnectionString = connectionString,
            Schema = schema,
        };

        try
        {
            await using var sink = new PostgresEventSink(options, NullLogger.Instance);

            var sentAt = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
            var twinEvent = new CloudEvent
            {
                Id = "msg-twin-1",
                Type = CloudEventFactory.DefaultTelemetryEventType,
                Source = new Uri("http://localhost/graph"),
                Time = sentAt,
                Subject = "sensor-1",
                DataSchema = new Uri("dtmi:com:example:Sensor;1"),
                Data = new JsonObject
                {
                    ["temperature"] = 23.5,
                    ["timestamp"] = "2026-12-11T09:59:59Z",
                },
            };
            var componentEvent = new CloudEvent
            {
                Id = "msg-component-1",
                Type = CloudEventFactory.DefaultTelemetryEventType,
                Source = new Uri("http://localhost/graph"),
                Time = sentAt,
                Subject = "building-floor-2/components/hvac-system",
                Data = new JsonObject { ["fanSpeed"] = 75 },
            };

            await sink.SendEventsAsync([twinEvent, componentEvent]);
            // A replay of the same batch must not double-write.
            await sink.SendEventsAsync([twinEvent, componentEvent]);

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"SELECT id, component_name, message_id, model_id, payload::text, "
                    + $"source_time_stamp FROM \"{schema}\".adt_telemetry_events ORDER BY message_id;",
                connection
            );
            await using var reader = await command.ExecuteReaderAsync();

            var rows = new List<(string Id, string? Component, string MessageId, JsonObject Payload)>();
            while (await reader.ReadAsync())
            {
                rows.Add(
                    (
                        reader.GetString(0),
                        reader.IsDBNull(1) ? null : reader.GetString(1),
                        reader.GetString(2),
                        JsonNode.Parse(reader.GetString(4))!.AsObject()
                    )
                );
            }

            Assert.Equal(2, rows.Count);
            Assert.Contains(
                rows,
                r =>
                    r.Id == "sensor-1"
                    && r.Component is null
                    && r.MessageId == "msg-twin-1"
                    && r.Payload["temperature"]?.GetValue<double>() == 23.5
                    && r.Payload["timestamp"]?.ToString() == "2026-12-11T09:59:59Z"
            );
            Assert.Contains(
                rows,
                r =>
                    r.Id == "building-floor-2"
                    && r.Component == "hvac-system"
                    && r.MessageId == "msg-component-1"
                    && r.Payload["fanSpeed"]?.GetValue<int>() == 75
            );
        }
        finally
        {
            await using var cleanup = new NpgsqlConnection(connectionString);
            await cleanup.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;",
                cleanup
            );
            await command.ExecuteNonQueryAsync();
        }
    }
}
