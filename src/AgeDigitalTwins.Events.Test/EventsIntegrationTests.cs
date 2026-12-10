using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Test;
using CloudNative.CloudEvents;
using Npgsql.Age;
using Xunit.Abstractions;
using SdkBasicDigitalTwin = Azure.DigitalTwins.Core.BasicDigitalTwin;
using SdkBasicRelationship = Azure.DigitalTwins.Core.BasicRelationship;

namespace AgeDigitalTwins.Events.Test;

// Define a collection to ensure Events tests run sequentially (not in parallel)
[CollectionDefinition("EventsIntegration", DisableParallelization = true)]
public class EventsIntegrationCollection;

[Collection("EventsIntegration")]
[Trait("Category", "Integration")]
public class EventsIntegrationTests : IClassFixture<EventsFixture>
{
    private readonly ITestOutputHelper _output;
    private readonly EventsFixture _fixture;

    // Convenience properties to access fixture members
    protected AgeDigitalTwinsClient Client => _fixture.Client;
    protected TestingEventSink TestSink => _fixture.TestSink;

    public EventsIntegrationTests(EventsFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task CreateDigitalTwin_ShouldGenerateTwinCreateEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;

        // Clear any existing events
        TestSink.ClearEvents();

        // Act
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Assert - Wait for the specific event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.Graph.Twin.Create",
            TimeSpan.FromSeconds(30)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.Graph.Twin.Create", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        _output.WriteLine($"Successfully captured twin create event for {uniqueTwinId}");
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
        _output.WriteLine($"Event Source: {receivedEvent.Source}");
    }

    [Fact]
    public async Task UpdateDigitalTwin_ShouldGenerateTwinUpdateEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Update the twin
        digitalTwin.Contents["diameter"] = 250.0; // Update diameter property
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Assert - Wait for the update event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.Graph.Twin.Update",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.Graph.Twin.Update", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        _output.WriteLine($"Successfully captured twin update event for {uniqueTwinId}");
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
    }

    [Fact]
    public async Task DeleteDigitalTwin_ShouldGenerateTwinDeleteEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Delete the twin
        await Client.DeleteDigitalTwinAsync(digitalTwin.Id);

        // Assert - Wait for the delete event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.Graph.Twin.Delete",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.Graph.Twin.Delete", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        _output.WriteLine($"Successfully captured twin delete event for {uniqueTwinId}");
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
    }

    [Fact]
    public async Task CreateRelationship_ShouldGenerateRelationshipCreateEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlRoom]);
            _output.WriteLine(
                $"Successfully created models: {string.Join(", ", JsonSerializer.Deserialize<JsonObject>(SampleData.DtdlRoom)?["@id"]?.ToString() ?? "unknown")}"
            );
        }
        catch (Exceptions.ModelAlreadyExistsException ex)
        {
            _output.WriteLine($"Models already exist: {ex.Message}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Failed to create models: {ex.Message}");
            throw;
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlTemperatureSensor]);
            _output.WriteLine(
                $"Successfully created models: {string.Join(", ", JsonSerializer.Deserialize<JsonObject>(SampleData.DtdlTemperatureSensor)?["@id"]?.ToString() ?? "unknown")}"
            );
        }
        catch (Exceptions.ModelAlreadyExistsException ex)
        {
            _output.WriteLine($"Models already exist: {ex.Message}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Failed to create models: {ex.Message}");
            throw;
        }

        var sourceTwinId = $"room_{Guid.NewGuid():N}";
        var targetTwinId = $"sensor_{Guid.NewGuid():N}";
        var relationshipId = $"rel_{Guid.NewGuid():N}";

        // Create twins
        var sourceTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinRoom1);
        sourceTwin!.Id = sourceTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(sourceTwin.Id, sourceTwin);

        var targetTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinTemperatureSensor1
        );
        targetTwin!.Id = targetTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(targetTwin.Id, targetTwin);

        // Clear events after twin creation
        TestSink.ClearEvents();

        // Act - Create relationship
        var relationship = new SdkBasicRelationship
        {
            Id = relationshipId,
            SourceId = sourceTwinId,
            TargetId = targetTwinId,
            Name = "rel_has_sensors",
        };

        await Client.CreateOrReplaceRelationshipAsync(sourceTwinId, relationshipId, relationship);

        // Assert - Wait for the relationship create event
        var expectedSubject = $"{sourceTwinId}/relationships/{relationshipId}";
        var receivedEvent = await TestSink.WaitForEventAsync(
            expectedSubject,
            "Konnektr.Graph.Relationship.Create",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.Graph.Relationship.Create", receivedEvent.Type);
        Assert.Equal(expectedSubject, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        _output.WriteLine($"Successfully captured relationship create event for {relationshipId}");
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
        _output.WriteLine($"Event Subject: {receivedEvent.Subject}");
    }

    [Fact]
    public async Task BatchOperations_ShouldGenerateMultipleEvents()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var twin1Id = $"crater1_{Guid.NewGuid():N}";
        var twin2Id = $"crater2_{Guid.NewGuid():N}";

        var twin1 = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        twin1!.Id = twin1Id;

        var twin2 = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        twin2!.Id = twin2Id;

        // Clear any existing events
        TestSink.ClearEvents();

        // Act - Create both twins (this should generate separate events due to our entity detection)
        await Client.CreateOrReplaceDigitalTwinsAsync([twin1, twin2]);

        // Assert - Wait for both events
        await Task.Delay(2000); // Give some time for events to be processed

        var allEvents = TestSink.GetCapturedEvents().ToList();
        var twin1Events = allEvents.Where(e => e.Subject == twin1Id).ToList();
        var twin2Events = allEvents.Where(e => e.Subject == twin2Id).ToList();

        Assert.True(twin1Events.Count > 0, $"Should have at least one event for {twin1Id}");
        Assert.True(twin2Events.Count > 0, $"Should have at least one event for {twin2Id}");

        _output.WriteLine($"Total events captured: {allEvents.Count}");
        _output.WriteLine($"Events for {twin1Id}: {twin1Events.Count}");
        _output.WriteLine($"Events for {twin2Id}: {twin2Events.Count}");

        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }
    }

    [Fact]
    public async Task CreateDigitalTwinWithProperties_ShouldGenerateDataHistoryEvents()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;
        digitalTwin.Contents["diameter"] = 150.0; // Add a property value

        // Clear any existing events
        TestSink.ClearEvents();

        // Act
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Assert - Wait for data history events
        await Task.Delay(2000); // Give some time for events to be processed

        var allEvents = TestSink.GetCapturedEvents().ToList();

        // Check for Twin Lifecycle event
        var lifecycleEvent = allEvents.FirstOrDefault(e =>
            e.Subject == uniqueTwinId && e.Type == "Konnektr.Graph.Twin.Lifecycle"
        );
        Assert.NotNull(lifecycleEvent);
        Assert.Equal("application/json", lifecycleEvent.DataContentType);

        // Check for Property Event (for the diameter property)
        var propertyEvent = allEvents.FirstOrDefault(e =>
            e.Subject == uniqueTwinId && e.Type == "Konnektr.Graph.Property.Event"
        );
        Assert.NotNull(propertyEvent);
        Assert.Equal("application/json", propertyEvent.DataContentType);

        // Verify property event data structure
        var propertyEventData = propertyEvent.Data as JsonObject;
        Assert.NotNull(propertyEventData);
        Assert.Equal(uniqueTwinId, propertyEventData["id"]?.ToString());
        Assert.Equal("dtmi:com:contoso:Crater;1", propertyEventData["modelId"]?.ToString());
        Assert.Equal("diameter", propertyEventData["key"]?.ToString());
        Assert.Equal("150", propertyEventData["value"]?.ToString());

        _output.WriteLine($"Successfully captured data history events for {uniqueTwinId}");
        _output.WriteLine($"Lifecycle Event: {lifecycleEvent.Type} - ID: {lifecycleEvent.Id}");
        _output.WriteLine($"Property Event: {propertyEvent.Type} - ID: {propertyEvent.Id}");
        _output.WriteLine($"Total events captured: {allEvents.Count}");

        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }
    }

    [Fact]
    public async Task UpdateDigitalTwinProperty_ShouldGeneratePropertyEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;
        digitalTwin.Contents["diameter"] = 100.0;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Update the property
        digitalTwin.Contents["diameter"] = 200.0;
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Assert - Wait for property event
        await Task.Delay(2000); // Give some time for events to be processed

        var allEvents = TestSink.GetCapturedEvents().ToList();

        _output.WriteLine($"Total events captured: {allEvents.Count}");
        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }

        // Check for Property Event - specifically look for the update event (value: 200)
        var propertyEvents = allEvents
            .Where(e => e.Subject == uniqueTwinId && e.Type == "Konnektr.Graph.Property.Event")
            .ToList();
        Assert.True(propertyEvents.Count > 0, "Should have at least one property event");

        // Find the property event with the updated value (200)
        var diameterPropertyEvent = propertyEvents.FirstOrDefault(e =>
        {
            var data = e.Data as JsonObject;
            return data != null
                && data["key"]?.ToString() == "diameter"
                && data["value"]?.ToString() == "200";
        });

        // If we didn't find the 200 value, let's check what values we do have
        if (diameterPropertyEvent == null)
        {
            _output.WriteLine("Property events found:");
            foreach (var evt in propertyEvents)
            {
                var data = evt.Data as JsonObject;
                _output.WriteLine($"  Key: {data?["key"]}, Value: {data?["value"]}");
            }
        }

        Assert.NotNull(diameterPropertyEvent);

        // Verify property event data structure
        var propertyEventData = diameterPropertyEvent.Data as JsonObject;
        Assert.NotNull(propertyEventData);
        Assert.Equal(uniqueTwinId, propertyEventData["id"]?.ToString());
        Assert.Equal("dtmi:com:contoso:Crater;1", propertyEventData["modelId"]?.ToString());
        Assert.Equal("diameter", propertyEventData["key"]?.ToString());
        Assert.Equal("200", propertyEventData["value"]?.ToString());

        _output.WriteLine($"Successfully captured property update event for {uniqueTwinId}");
        _output.WriteLine(
            $"Property Event: {diameterPropertyEvent.Type} - ID: {diameterPropertyEvent.Id}"
        );
        _output.WriteLine($"Property Key: {propertyEventData["key"]}");
        _output.WriteLine($"Property Value: {propertyEventData["value"]}");
    }

    [Fact]
    public async Task DeleteDigitalTwinProperty_ShouldGeneratePropertyEventWithDeletingUser()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var trackingClient = _fixture.ClientWithTrackLastUpdatedBy;
        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<AgeDigitalTwins.Models.BasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;
        digitalTwin.Contents["diameter"] = 100.0;

        // Create with the standard (non-tracking) client so the property has no per-property
        // lastUpdatedBy at all — this is the shape the reporter saw: the delete event had an
        // empty UpdatedBy column because nothing identified the deleter.
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        TestSink.ClearEvents();

        // Act - remove the property (JSON Patch remove, as ADT clients send it) as a tracked user
        var patch = new Json.Patch.JsonPatch([
            Json.Patch.PatchOperation.Remove(Json.Pointer.JsonPointer.Parse("/diameter")),
        ]);
        await trackingClient.UpdateDigitalTwinAsync(uniqueTwinId, patch, null, "deleting-user");

        // Assert - poll for the delete property event
        CloudNative.CloudEvents.CloudEvent? deleteEvent = null;
        var endTime = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < endTime)
        {
            deleteEvent = TestSink
                .GetCapturedEvents()
                .FirstOrDefault(e =>
                {
                    var data = e.Data as JsonObject;
                    return e.Subject == uniqueTwinId
                        && e.Type == "Konnektr.Graph.Property.Event"
                        && data?["key"]?.ToString() == "diameter"
                        && data["action"]?.ToString() == "Delete";
                });
            if (deleteEvent is not null)
                break;
            await Task.Delay(100);
        }

        foreach (var evt in TestSink.GetCapturedEvents().Where(e => e.Subject == uniqueTwinId))
        {
            _output.WriteLine($"Event: {evt.Type} — {(evt.Data as JsonNode)?.ToJsonString()}");
        }

        Assert.NotNull(deleteEvent);

        var deleteEventData = deleteEvent.Data as JsonObject;
        Assert.NotNull(deleteEventData);
        Assert.Null(deleteEventData["value"]);
        // The delete event must name the caller that performed the delete — the per-property
        // $metadata entry is not refreshed by a removal, so it still names "creator-user".
        Assert.Equal("deleting-user", deleteEventData["updatedBy"]?.ToString());
    }

    [Fact]
    public async Task CreateRelationship_ShouldGenerateRelationshipLifecycleEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlRoom]);
            _output.WriteLine(
                $"Successfully created models: {string.Join(", ", JsonSerializer.Deserialize<JsonObject>(SampleData.DtdlRoom)?["@id"]?.ToString() ?? "unknown")}"
            );
        }
        catch (Exceptions.ModelAlreadyExistsException ex)
        {
            _output.WriteLine($"Models already exist: {ex.Message}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Failed to create models: {ex.Message}");
            throw;
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlTemperatureSensor]);
            _output.WriteLine(
                $"Successfully created models: {string.Join(", ", JsonSerializer.Deserialize<JsonObject>(SampleData.DtdlTemperatureSensor)?["@id"]?.ToString() ?? "unknown")}"
            );
        }
        catch (Exceptions.ModelAlreadyExistsException ex)
        {
            _output.WriteLine($"Models already exist: {ex.Message}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Failed to create models: {ex.Message}");
            throw;
        }

        var sourceTwinId = $"room_{Guid.NewGuid():N}";
        var targetTwinId = $"sensor_{Guid.NewGuid():N}";
        var relationshipId = $"rel_{Guid.NewGuid():N}";

        // Create twins
        var sourceTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinRoom1);
        sourceTwin!.Id = sourceTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(sourceTwin.Id, sourceTwin);

        var targetTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinTemperatureSensor1
        );
        targetTwin!.Id = targetTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(targetTwin.Id, targetTwin);

        // Clear events after twin creation
        TestSink.ClearEvents();

        // Act - Create relationship
        var relationship = new SdkBasicRelationship
        {
            Id = relationshipId,
            SourceId = sourceTwinId,
            TargetId = targetTwinId,
            Name = "rel_has_sensors",
        };

        await Client.CreateOrReplaceRelationshipAsync(sourceTwinId, relationshipId, relationship);

        // Assert - Wait for relationship lifecycle event
        await Task.Delay(2000); // Give some time for events to be processed

        var allEvents = TestSink.GetCapturedEvents().ToList();
        var expectedSubject = $"{sourceTwinId}/relationships/{relationshipId}";

        _output.WriteLine($"Total events captured: {allEvents.Count}");
        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }

        // Check for Relationship Lifecycle event
        var relationshipLifecycleEvent = allEvents.FirstOrDefault(e =>
            e.Subject == expectedSubject && e.Type == "Konnektr.Graph.Relationship.Lifecycle"
        );
        Assert.NotNull(relationshipLifecycleEvent);
        Assert.Equal("application/json", relationshipLifecycleEvent.DataContentType);

        // Verify relationship lifecycle event data structure
        var relationshipEventData = relationshipLifecycleEvent.Data as JsonObject;
        Assert.NotNull(relationshipEventData);
        Assert.Equal(sourceTwinId, relationshipEventData["source"]?.ToString());
        Assert.Equal(targetTwinId, relationshipEventData["target"]?.ToString());
        Assert.Equal("rel_has_sensors", relationshipEventData["name"]?.ToString());
        Assert.Equal(relationshipId, relationshipEventData["relationshipId"]?.ToString());
        Assert.Equal("Create", relationshipEventData["action"]?.ToString());

        _output.WriteLine(
            $"Successfully captured relationship lifecycle event for {relationshipId}"
        );
        _output.WriteLine(
            $"Lifecycle Event: {relationshipLifecycleEvent.Type} - ID: {relationshipLifecycleEvent.Id}"
        );
        _output.WriteLine($"Relationship Action: {relationshipEventData["action"]}");
        _output.WriteLine(
            $"Source: {relationshipEventData["source"]} -> Target: {relationshipEventData["target"]}"
        );
    }

    [Fact]
    public async Task ImportJob_WithMultipleTwinsAndRelationships_ShouldGenerateAllEventTypes()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        // Clear any existing events
        TestSink.ClearEvents();

        // Expanded ND-JSON data with multiple twins and relationships using unique model IDs
        var sampleData =
            @"{""Section"": ""Header""}
{""fileVersion"": ""1.0.0"", ""author"": ""test"", ""organization"": ""contoso""}
{""Section"": ""Models""}
{""@id"":""dtmi:com:adt:dtsample:room;2"",""@type"":""Interface"",""@context"":[""dtmi:dtdl:context;3"",""dtmi:dtdl:extension:quantitativeTypes;1""],""displayName"":""Room v2"",""contents"":[{""@type"":""Property"",""name"":""name"",""schema"":""string""},{""@type"":""Property"",""name"":""temperature"",""schema"":""double""},{""@type"":[""Property"",""Humidity""],""name"":""humidity"",""schema"":""double"",""unit"":""gramPerCubicMetre""},{""@type"":""Relationship"",""@id"":""dtmi:com:adt:dtsample:room:rel_has_sensors;2"",""name"":""rel_has_sensors"",""displayName"":""Room has sensors""}]}
{""@id"":""dtmi:com:adt:dtsample:tempsensor;2"",""@type"":""Interface"",""@context"":[""dtmi:dtdl:context;3"",""dtmi:dtdl:extension:quantitativeTypes;1""],""displayName"":""Temperature Sensor v2"",""contents"":[{""@type"":""Property"",""name"":""name"",""schema"":""string""},{""@type"":""Property"",""name"":""temperature"",""schema"":""double""}]}
{""@id"":""dtmi:com:contoso:Crater;2"",""@type"":""Interface"",""@context"":""dtmi:dtdl:context;3"",""displayName"":""Import Test Crater"",""contents"":[{""@type"":""Property"",""name"":""diameter"",""schema"":""double""},{""@type"":""Property"",""name"":""depth"",""schema"":""double""}]}
{""Section"": ""Twins""}
{""$dtId"":""room1"",""$metadata"":{""$model"":""dtmi:com:adt:dtsample:room;2""},""name"":""Room 1"",""temperature"":22.5,""humidity"":45.0}
{""$dtId"":""room2"",""$metadata"":{""$model"":""dtmi:com:adt:dtsample:room;2""},""name"":""Room 2"",""temperature"":21.0,""humidity"":50.0}
{""$dtId"":""sensor1"",""$metadata"":{""$model"":""dtmi:com:adt:dtsample:tempsensor;2""},""name"":""Temperature Sensor 1"",""temperature"":22.3}
{""$dtId"":""sensor2"",""$metadata"":{""$model"":""dtmi:com:adt:dtsample:tempsensor;2""},""name"":""Temperature Sensor 2"",""temperature"":21.8}
{""$dtId"":""crater1"",""$metadata"":{""$model"":""dtmi:com:contoso:Crater;2""},""diameter"":150.0,""depth"":30.0}
{""$dtId"":""crater2"",""$metadata"":{""$model"":""dtmi:com:contoso:Crater;2""},""diameter"":200.0,""depth"":45.0}
{""Section"": ""Relationships""}
{""$sourceId"":""room1"",""$relationshipId"":""room1_sensor1"",""$targetId"":""sensor1"",""$relationshipName"":""rel_has_sensors""}
{""$sourceId"":""room1"",""$relationshipId"":""room1_sensor2"",""$targetId"":""sensor2"",""$relationshipName"":""rel_has_sensors""}
{""$sourceId"":""room2"",""$relationshipId"":""room2_sensor1"",""$targetId"":""sensor1"",""$relationshipName"":""rel_has_sensors""}";

        using var inputStream = new MemoryStream(Encoding.UTF8.GetBytes(sampleData));
        using var outputStream = new MemoryStream();

        var options = new ImportJobOptions
        {
            ContinueOnFailure = true,
            OperationTimeout = TimeSpan.FromSeconds(60),
            LeaveOpen = true,
        };

        // Act
        var jobId = $"test-import-events-{Guid.NewGuid().ToString("N")[..8]}";
        var result = await Client.ImportGraphAsync(jobId, inputStream, outputStream, options);

        // Log result details BEFORE assertions for debugging
        outputStream.Position = 0;
        using var logReader = new StreamReader(outputStream);
        var logContent = await logReader.ReadToEndAsync();

        _output.WriteLine("Import Job Result:");
        _output.WriteLine($"Job ID: {result.Id}");
        _output.WriteLine($"Status: {result.Status}");
        _output.WriteLine($"Start Time: {result.CreatedDateTime}");
        _output.WriteLine($"End Time: {result.FinishedDateTime}");
        _output.WriteLine($"Models Created: {result.ModelsCreated}");
        _output.WriteLine($"Twins Created: {result.TwinsCreated}");
        _output.WriteLine($"Relationships Created: {result.RelationshipsCreated}");
        _output.WriteLine($"Error Count: {result.ErrorCount}");
        _output.WriteLine("Log Output:");
        _output.WriteLine(logContent);

        // Wait for events to be processed
        await Task.Delay(5000); // Give more time for all events to be processed

        // Assert import was successful (or mostly successful with continue on failure)
        Assert.NotNull(result);
        // With continue on failure, some models may fail but twins should succeed
        Assert.True(
            result.TwinsCreated >= 4,
            $"Expected at least 4 twins created, got {result.TwinsCreated}"
        ); // room1, room2, sensor1, sensor2 minimum
        Assert.True(
            result.RelationshipsCreated >= 3,
            $"Expected at least 3 relationships created, got {result.RelationshipsCreated}"
        ); // 3 relationships

        // Get all captured events
        var allEvents = TestSink.GetCapturedEvents().ToList();

        _output.WriteLine($"Total events captured: {allEvents.Count}");
        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }

        // Verify Twin Lifecycle events (one for each twin created)
        var twinLifecycleEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Twin.Lifecycle")
            .ToList();
        var expectedTwinIds = new[]
        {
            "room1",
            "room2",
            "sensor1",
            "sensor2",
            "crater1",
            "crater2",
        };

        Assert.True(
            twinLifecycleEvents.Count >= 4,
            $"Expected at least 4 twin lifecycle events, got {twinLifecycleEvents.Count}"
        );

        // Verify that we have events for the core twins that should definitely work
        var coreTwinIds = new[] { "room1", "room2", "sensor1", "sensor2" };
        foreach (var twinId in coreTwinIds)
        {
            var twinEvent = twinLifecycleEvents.FirstOrDefault(e => e.Subject == twinId);
            if (twinEvent != null)
            {
                var eventData = twinEvent.Data as JsonObject;
                Assert.NotNull(eventData);

                // Debug: output the actual event data structure
                _output.WriteLine($"Debug - Twin Lifecycle event data for {twinId}:");
                _output.WriteLine($"Event Data: {eventData}");
                foreach (var kvp in eventData)
                {
                    _output.WriteLine($"  {kvp.Key}: {kvp.Value}");
                }

                // Check if the event data has the expected structure
                if (eventData.ContainsKey("id"))
                {
                    Assert.Equal(twinId, eventData["id"]?.ToString());
                }
                if (eventData.ContainsKey("action"))
                {
                    Assert.Equal("Create", eventData["action"]?.ToString());
                }

                _output.WriteLine($"✓ Twin Lifecycle event verified for {twinId}");
            }
            else
            {
                _output.WriteLine($"⚠ Twin Lifecycle event NOT found for {twinId}");
            }
        }

        // Verify Property events (one for each property of each twin)
        var propertyEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Property.Event")
            .ToList();
        Assert.True(
            propertyEvents.Count >= 8,
            $"Expected at least 8 property events, got {propertyEvents.Count}"
        ); // Each of 4 core twins has 2 properties minimum

        // Verify specific property events for some twins.
        // Pin to THIS import: other test classes share this sink/database and create
        // a `crater1` twin with diameter=100 (SampleData.TwinCrater, Crater;1);
        // an unpinned FirstOrDefault can pick that stale event over this import's
        // crater1 (Crater;2, diameter=150.0) — observed flake in PR #134 CI.
        var room1TempEvent = propertyEvents.FirstOrDefault(e =>
        {
            var data = e.Data as JsonObject;
            return e.Subject == "room1"
                && data?["modelId"]?.ToString() == "dtmi:com:adt:dtsample:room;2"
                && data?["key"]?.ToString() == "temperature";
        });
        if (room1TempEvent != null)
        {
            var room1TempData = room1TempEvent.Data as JsonObject;
            Assert.Equal("22.5", room1TempData?["value"]?.ToString());
            _output.WriteLine("✓ Room1 temperature property event verified");
        }

        // Check for crater events if they were created successfully.
        // Pinned to this import's model (Crater;2) — see the room1 pin above.
        var crater1DiameterEvent = propertyEvents.FirstOrDefault(e =>
        {
            var data = e.Data as JsonObject;
            return e.Subject == "crater1"
                && data?["modelId"]?.ToString() == "dtmi:com:contoso:Crater;2"
                && data?["key"]?.ToString() == "diameter";
        });
        if (crater1DiameterEvent != null)
        {
            var crater1DiameterData = crater1DiameterEvent.Data as JsonObject;
            Assert.Equal("150.0", crater1DiameterData?["value"]?.ToString());
            _output.WriteLine("✓ Crater1 diameter property event verified");
        }

        _output.WriteLine($"✓ Property events verified: {propertyEvents.Count} total");

        // Verify Relationship Lifecycle events
        var relationshipLifecycleEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Relationship.Lifecycle")
            .ToList();
        Assert.True(
            relationshipLifecycleEvents.Count >= 3,
            $"Expected at least 3 relationship lifecycle events, got {relationshipLifecycleEvents.Count}"
        );

        var expectedRelationships = new[]
        {
            ("room1", "room1_sensor1", "sensor1"),
            ("room1", "room1_sensor2", "sensor2"),
            ("room2", "room2_sensor1", "sensor1"),
        };

        foreach (var (sourceId, relationshipId, targetId) in expectedRelationships)
        {
            var expectedSubject = $"{sourceId}/relationships/{relationshipId}";
            var relEvent = relationshipLifecycleEvents.FirstOrDefault(e =>
                e.Subject == expectedSubject
            );
            Assert.NotNull(relEvent);

            var eventData = relEvent.Data as JsonObject;
            Assert.NotNull(eventData);
            Assert.Equal(sourceId, eventData["source"]?.ToString());
            Assert.Equal(targetId, eventData["target"]?.ToString());
            Assert.Equal("rel_has_sensors", eventData["name"]?.ToString());
            Assert.Equal(relationshipId, eventData["relationshipId"]?.ToString());
            Assert.Equal("Create", eventData["action"]?.ToString());

            _output.WriteLine($"✓ Relationship Lifecycle event verified for {relationshipId}");
        }

        // Verify we have events for all expected subjects
        var subjects = allEvents.Select(e => e.Subject).Distinct().ToList();
        _output.WriteLine($"Event subjects found: {string.Join(", ", subjects)}");

        // Summary
        _output.WriteLine("\n=== EVENT GENERATION SUMMARY ===");
        _output.WriteLine($"Import Job Result: {result.Status}");
        _output.WriteLine($"Models Created: {result.ModelsCreated}");
        _output.WriteLine($"Twins Created: {result.TwinsCreated}");
        _output.WriteLine($"Relationships Created: {result.RelationshipsCreated}");
        _output.WriteLine($"Total Events Generated: {allEvents.Count}");
        _output.WriteLine($"Twin Lifecycle Events: {twinLifecycleEvents.Count}");
        _output.WriteLine($"Property Events: {propertyEvents.Count}");
        _output.WriteLine($"Relationship Lifecycle Events: {relationshipLifecycleEvents.Count}");
        _output.WriteLine("✓ All event types successfully generated and verified!");
    }

    [Fact]
    public async Task ImportJob_WithUpdatesAndNewEntities_ShouldGenerateCorrectEventTypes()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        // Step 1: Create models first
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCrater]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCelestialBody]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlPlanet]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlMoon]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }

        // Step 2: Create some initial twins and relationships using regular API calls
        var earthTwin = new SdkBasicDigitalTwin
        {
            Id = "earth",
            Metadata = { ModelId = "dtmi:com:contoso:Planet;1" },
            Contents =
            {
                ["name"] = "Earth",
                ["mass"] = 5.972e10,
                ["hasLife"] = true,
            },
        };

        var moonTwin = new SdkBasicDigitalTwin
        {
            Id = "moon",
            Metadata = { ModelId = "dtmi:com:contoso:Moon;1" },
            Contents = { ["name"] = "Moon", ["mass"] = 7.342e10 },
        };

        var marsTwin = new SdkBasicDigitalTwin
        {
            Id = "mars",
            Metadata = { ModelId = "dtmi:com:contoso:Planet;1" },
            Contents =
            {
                ["name"] = "Mars",
                ["mass"] = 6.39e10,
                ["hasLife"] = false,
            },
        };

        await Client.CreateOrReplaceDigitalTwinAsync(earthTwin.Id, earthTwin);
        await Client.CreateOrReplaceDigitalTwinAsync(moonTwin.Id, moonTwin);
        await Client.CreateOrReplaceDigitalTwinAsync(marsTwin.Id, marsTwin);

        // Create a satellite relationship between Earth and Moon
        var satelliteRelationship = new SdkBasicRelationship
        {
            Id = "earth_moon_satellite",
            SourceId = "earth",
            TargetId = "moon",
            Name = "satellites",
            Properties = { ["Distance"] = 384400.0 }, // km
        };

        await Client.CreateOrReplaceRelationshipAsync(
            earthTwin.Id,
            satelliteRelationship.Id,
            satelliteRelationship
        );

        // Wait a moment for initial events to be processed, then clear them.
        // Poll until ALL initial events have actually been captured — the twin
        // Creates AND the satellite relationship's Create/Lifecycle/property
        // event. A fixed sleep races the replication pipeline, and any initial
        // event arriving AFTER the clear looks exactly like a spurious
        // create-for-existing-entity in the assertions below (twin Create and
        // relationship Lifecycle alike; observed flakes on main and in PR #134 CI,
        // runs 48576912059 / 48588212082).
        var drainDeadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < drainDeadline)
        {
            var drained = TestSink.GetCapturedEvents();
            var haveAllCreates =
                new[] { "earth", "moon", "mars" }.All(id =>
                    drained.Any(e =>
                        e.Subject == id && e.Type == "Konnektr.Graph.Twin.Create"
                    )
                )
                && drained.Any(e =>
                    e.Subject == "earth/relationships/earth_moon_satellite"
                    && e.Type == "Konnektr.Graph.Relationship.Lifecycle"
                );
            if (haveAllCreates)
            {
                break;
            }
            await Task.Delay(100);
        }
        TestSink.ClearEvents();

        // Step 3: Create an import job that will update existing entities and create new ones
        var updateData =
            @"{""Section"": ""Header""}
{""fileVersion"": ""1.0.0"", ""author"": ""update-test"", ""organization"": ""contoso""}
{""Section"": ""Twins""}
{""$dtId"":""earth"",""$metadata"":{""$model"":""dtmi:com:contoso:Planet;1""},""name"":""Earth (Updated)"",""mass"":5.972e24,""hasLife"":true,""temperature"":15.0}
{""$dtId"":""mars"",""$metadata"":{""$model"":""dtmi:com:contoso:Planet;1""},""name"":""Mars (Updated)"",""mass"":6.39e23,""hasLife"":false,""temperature"":-63.0}
{""$dtId"":""jupiter"",""$metadata"":{""$model"":""dtmi:com:contoso:Planet;1""},""name"":""Jupiter"",""mass"":1.898e27,""hasLife"":false,""temperature"":-110.0}
{""$dtId"":""europa"",""$metadata"":{""$model"":""dtmi:com:contoso:Moon;1""},""name"":""Europa"",""mass"":4.8e22,""temperature"":-160.0}
{""Section"": ""Relationships""}
{""$sourceId"":""earth"",""$relationshipId"":""earth_moon_satellite"",""$targetId"":""moon"",""$relationshipName"":""satellites"",""Distance"":384400.5}
{""$sourceId"":""jupiter"",""$relationshipId"":""jupiter_europa_satellite"",""$targetId"":""europa"",""$relationshipName"":""satellites"",""Distance"":671034.0}";

        using var inputStream = new MemoryStream(Encoding.UTF8.GetBytes(updateData));
        using var outputStream = new MemoryStream();

        var options = new ImportJobOptions
        {
            ContinueOnFailure = true,
            OperationTimeout = TimeSpan.FromSeconds(60),
            LeaveOpen = true,
        };

        // Act
        var jobId = $"test-update-events-{Guid.NewGuid().ToString("N")[..8]}";
        var result = await Client.ImportGraphAsync(jobId, inputStream, outputStream, options);

        // Log result details
        outputStream.Position = 0;
        using var logReader = new StreamReader(outputStream);
        var logContent = await logReader.ReadToEndAsync();

        _output.WriteLine("Import Job Update Result:");
        _output.WriteLine($"Job ID: {result.Id}");
        _output.WriteLine($"Status: {result.Status}");
        _output.WriteLine($"Twins Created: {result.TwinsCreated}");
        _output.WriteLine($"Relationships Created: {result.RelationshipsCreated}");
        _output.WriteLine($"Error Count: {result.ErrorCount}");
        _output.WriteLine("Log Output:");
        _output.WriteLine(logContent);

        // Wait for events to be processed
        await Task.Delay(5000);

        // Assert
        Assert.NotNull(result);
        Assert.True(
            result.TwinsCreated >= 2,
            $"Expected at least 2 new twins created, got {result.TwinsCreated}"
        ); // jupiter, europa
        Assert.True(
            result.RelationshipsCreated >= 1,
            $"Expected at least 1 new relationship created, got {result.RelationshipsCreated}"
        ); // jupiter_europa_satellite

        // Get all captured events
        var allEvents = TestSink.GetCapturedEvents().ToList();

        _output.WriteLine($"\nTotal events captured: {allEvents.Count}");
        foreach (var evt in allEvents)
        {
            _output.WriteLine($"Event: {evt.Type} - Subject: {evt.Subject} - ID: {evt.Id}");
        }

        // Event Notification Events
        var twinCreateEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Twin.Create")
            .ToList();
        var twinUpdateEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Twin.Update")
            .ToList();
        var relationshipCreateEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Relationship.Create")
            .ToList();
        var relationshipUpdateEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Relationship.Update")
            .ToList();

        // Data History Events
        var twinLifecycleEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Twin.Lifecycle")
            .ToList();
        var twinPropertyEvents = allEvents
            .Where(e =>
                e.Type == "Konnektr.Graph.Property.Event"
                && e.Subject?.Contains("/relationships/") == false
            )
            .ToList();
        var relationshipLifecycleEvents = allEvents
            .Where(e => e.Type == "Konnektr.Graph.Relationship.Lifecycle")
            .ToList();
        var relationshipPropertyEvents = allEvents
            .Where(e =>
                e.Type == "Konnektr.Graph.Property.Event"
                && e.Subject?.Contains("/relationships/") == true
            )
            .ToList();

        // Should have Create events for new twins (jupiter, europa)
        var jupiterCreateEvent = twinCreateEvents.FirstOrDefault(e => e.Subject == "jupiter");
        var europaCreateEvent = twinCreateEvents.FirstOrDefault(e => e.Subject == "europa");
        Assert.NotNull(jupiterCreateEvent);
        Assert.NotNull(europaCreateEvent);

        // Verify Lifecycle events
        var jupiterLifecycleEvent = twinLifecycleEvents.FirstOrDefault(e => e.Subject == "jupiter");
        var europaLifecycleEvent = twinLifecycleEvents.FirstOrDefault(e => e.Subject == "europa");
        Assert.NotNull(jupiterLifecycleEvent);
        Assert.NotNull(europaLifecycleEvent);

        // Should not have Create events for existing twins (earth, mars)
        var earthCreateEvent = twinCreateEvents.FirstOrDefault(e => e.Subject == "earth");
        var marsCreateEvent = twinCreateEvents.FirstOrDefault(e => e.Subject == "mars");
        Assert.Null(earthCreateEvent);
        Assert.Null(marsCreateEvent);

        // Should not have lifecycle events for existing twins (earth, mars)
        var earthLifecycleEvent = twinLifecycleEvents.FirstOrDefault(e => e.Subject == "earth");
        var marsLifecycleEvent = twinLifecycleEvents.FirstOrDefault(e => e.Subject == "mars");
        Assert.Null(earthLifecycleEvent);
        Assert.Null(marsLifecycleEvent);

        // Should have Update events for existing twins (earth, mars)
        var earthUpdateEvent = twinUpdateEvents.FirstOrDefault(e => e.Subject == "earth");
        var marsUpdateEvent = twinUpdateEvents.FirstOrDefault(e => e.Subject == "mars");
        Assert.NotNull(earthUpdateEvent);
        Assert.NotNull(marsUpdateEvent);

        // Should have property events for updated name and new temperature property
        var earthNamePropertyEvent = twinPropertyEvents.FirstOrDefault(e =>
        {
            var data = e.Data as JsonObject;
            return e.Subject == "earth" && data?["key"]?.ToString() == "name";
        });
        Assert.NotNull(earthNamePropertyEvent);

        var earthTempPropertyEvent = twinPropertyEvents.FirstOrDefault(e =>
        {
            var data = e.Data as JsonObject;
            return e.Subject == "earth" && data?["key"]?.ToString() == "temperature";
        });
        Assert.NotNull(earthTempPropertyEvent);
        var earthTempData = earthTempPropertyEvent.Data as JsonObject;
        Assert.Equal("15.0", earthTempData?["value"]?.ToString());

        // Should have Create event for new relationship (jupiter_europa_satellite)
        var jupiterEuropaCreateEvent = relationshipCreateEvents.FirstOrDefault(e =>
            e.Subject?.Contains("jupiter_europa_satellite") == true
        );
        Assert.NotNull(jupiterEuropaCreateEvent);

        // Should have Lifecycle event for new relationship (jupiter_europa_satellite)
        _output.WriteLine(
            $"Relationship Lifecycle Events found: {relationshipLifecycleEvents.Count}"
        );
        foreach (var relEvent in relationshipLifecycleEvents)
        {
            _output.WriteLine($"  Relationship Lifecycle: {relEvent.Subject} - {relEvent.Type}");
        }

        var jupiterEuropaLifecycleEvent = relationshipLifecycleEvents.FirstOrDefault(e =>
            e.Subject?.Contains("jupiter_europa_satellite") == true
        );
        Assert.NotNull(jupiterEuropaLifecycleEvent);
        var jupiterEuropaEventData = jupiterEuropaLifecycleEvent.Data as JsonObject;
        Assert.Equal("Create", jupiterEuropaEventData!["action"]?.ToString());

        // Should NOT have a lifecycle event for existing relationship (earth_moon_satellite)
        var earthMoonLifecycleEvent = relationshipLifecycleEvents.FirstOrDefault(e =>
            e.Subject?.Contains("earth_moon_satellite") == true
        );
        Assert.Null(earthMoonLifecycleEvent);

        // For existing relationship (earth_moon_satellite), we should have a Property Event for the Distance update
        var earthMoonPropertyEvent = relationshipPropertyEvents.FirstOrDefault(e =>
            e.Subject?.Contains("earth_moon_satellite") == true
        );
        Assert.NotNull(earthMoonPropertyEvent);

        var earthMoonPropertyData = earthMoonPropertyEvent.Data as JsonObject;
        Assert.NotNull(earthMoonPropertyData);
        Assert.Equal("Distance", earthMoonPropertyData["key"]?.ToString());
        Assert.Equal("384400.5", earthMoonPropertyData["value"]?.ToString());
        Assert.Equal("earth", earthMoonPropertyData["id"]?.ToString());
        Assert.Equal("Update", earthMoonPropertyData["action"]?.ToString());
        Assert.Equal("moon", earthMoonPropertyData["relationshipTarget"]?.ToString());
        Assert.Equal("earth_moon_satellite", earthMoonPropertyData["relationshipId"]?.ToString());
        _output.WriteLine("✓ Earth-Moon relationship property update event verified");

        // Summary
        _output.WriteLine("\n=== UPDATE/CREATE EVENT VERIFICATION SUMMARY ===");
        _output.WriteLine($"Twin Create Events: {twinCreateEvents.Count}");
        _output.WriteLine($"Twin Update Events: {twinUpdateEvents.Count}");
        _output.WriteLine($"Relationship Create Events: {relationshipCreateEvents.Count}");
        _output.WriteLine($"Relationship Update Events: {relationshipUpdateEvents.Count}");
        _output.WriteLine($"Twin Lifecycle Events: {twinLifecycleEvents.Count}");
        _output.WriteLine($"Twin Property Events: {twinPropertyEvents.Count}");
        _output.WriteLine($"Relationship Lifecycle Events: {relationshipLifecycleEvents.Count}");
        _output.WriteLine($"Relationship Property Events: {relationshipPropertyEvents.Count}");
        _output.WriteLine("✓ All update and create event types successfully verified!");
    }

    [Fact]
    public async Task PublishTelemetryAsync_ShouldGenerateTelemetryEvents()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlTemperatureSensor];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"temp_sensor_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinTemperatureSensor1
        );
        digitalTwin!.Id = uniqueTwinId;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Publish telemetry
        var telemetryData = new
        {
            temperature = 25.5,
            humidity = 60.0,
            timestamp = DateTime.UtcNow,
        };

        await Client.PublishTelemetryAsync(uniqueTwinId, telemetryData);

        // Assert - Wait for telemetry event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.IoT.Telemetry",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.IoT.Telemetry", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        // Verify DataSchema contains the model ID
        Assert.NotNull(receivedEvent.DataSchema);
        Assert.Equal("dtmi:com:adt:dtsample:tempsensor;1", receivedEvent.DataSchema.ToString());

        // Debug output
        _output.WriteLine($"Event Data Type: {receivedEvent.Data?.GetType()}");
        _output.WriteLine($"Event Data Value: {receivedEvent.Data}");

        // Verify telemetry data
        var eventData = receivedEvent.Data as JsonObject;
        Assert.NotNull(eventData);
        Assert.Equal("25.5", eventData["temperature"]?.ToString());
        Assert.Equal("60", eventData["humidity"]?.ToString());

        _output.WriteLine($"Successfully captured telemetry event for {uniqueTwinId}");
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
        _output.WriteLine($"DataSchema: {receivedEvent.DataSchema}");
        _output.WriteLine($"Telemetry Data: {JsonSerializer.Serialize(eventData)}");
    }

    [Fact]
    public async Task PublishComponentTelemetryAsync_ShouldGenerateComponentTelemetryEvents()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCrater]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCelestialBody]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlPlanet]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Models already exist, ignore
        }

        var uniqueTwinId = $"planet_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinPlanetEarth
        );
        digitalTwin!.Id = uniqueTwinId;

        // Ensure the deepestCrater component exists (Planet model has this component)
        digitalTwin.Contents["deepestCrater"] = new JsonObject
        {
            ["$metadata"] = new JsonObject(),
            ["diameter"] = 150.0,
            ["depth"] = 30.0,
        };

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Publish component telemetry
        var componentTelemetryData = new
        {
            temperature = 32.1,
            timestamp = DateTime.UtcNow, // Not in DTDL, doesn't matter, no validation
        };

        await Client.PublishComponentTelemetryAsync(
            uniqueTwinId,
            "deepestCrater",
            componentTelemetryData
        );

        // Assert - Wait for component telemetry event
        var expectedSubject = $"{uniqueTwinId}/components/deepestCrater";
        var receivedEvent = await TestSink.WaitForEventAsync(
            expectedSubject,
            "Konnektr.IoT.Telemetry",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.IoT.Telemetry", receivedEvent.Type);
        Assert.Equal(expectedSubject, receivedEvent.Subject);
        Assert.Equal("application/json", receivedEvent.DataContentType);

        // Verify DataSchema contains the model ID
        Assert.NotNull(receivedEvent.DataSchema);
        Assert.Equal("dtmi:com:contoso:Planet;1", receivedEvent.DataSchema.ToString());

        // Verify component telemetry data
        var eventData = receivedEvent.Data as JsonObject;
        Assert.NotNull(eventData);
        Assert.Equal("32.1", eventData["temperature"]?.ToString());
        Assert.Equal(
            componentTelemetryData.timestamp,
            DateTime.Parse(
                eventData["timestamp"]?.ToString() ?? "",
                null,
                System.Globalization.DateTimeStyles.RoundtripKind
            )
        );

        _output.WriteLine(
            $"Successfully captured component telemetry event for {uniqueTwinId}/deepestCrater"
        );
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Event Type: {receivedEvent.Type}");
        _output.WriteLine($"Subject: {receivedEvent.Subject}");
        _output.WriteLine($"DataSchema: {receivedEvent.DataSchema}");
        _output.WriteLine($"Component Telemetry Data: {JsonSerializer.Serialize(eventData)}");
    }

    [Fact]
    public async Task PublishTelemetryAsync_WithMessageId_ShouldUseProvidedMessageId()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlTemperatureSensor];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"temp_sensor_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinTemperatureSensor1
        );
        digitalTwin!.Id = uniqueTwinId;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Publish telemetry with custom message ID
        var customMessageId = $"msg_{Guid.NewGuid():N}";
        var telemetryData = new { temperature = 30.0, pressure = 1013.25 };

        await Client.PublishTelemetryAsync(uniqueTwinId, telemetryData, messageId: customMessageId);

        // Assert - Wait for telemetry event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.IoT.Telemetry",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal(customMessageId, receivedEvent.Id);
        Assert.Equal("Konnektr.IoT.Telemetry", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);

        // Verify telemetry data
        var eventData = receivedEvent.Data as JsonObject;
        Assert.NotNull(eventData);
        Assert.Equal("30", eventData["temperature"]?.ToString());
        Assert.Equal("1013.25", eventData["pressure"]?.ToString());

        _output.WriteLine(
            $"Successfully captured telemetry event with custom message ID: {customMessageId}"
        );
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"Telemetry Data: {JsonSerializer.Serialize(eventData)}");
    }

    [Fact]
    public async Task PublishTelemetryAsync_ForNonExistentTwin_ShouldStillGenerateEvents()
    {
        // Arrange - This test verifies that telemetry can be published even for twins that don't exist yet
        // which is a common scenario in IoT where devices send data before being registered
        var nonExistentTwinId = $"phantom_device_{Guid.NewGuid():N}";

        // Clear any existing events
        TestSink.ClearEvents();

        // Act - Publish telemetry for non-existent twin
        var telemetryData = new { temperature = 18.5, batteryLevel = 85 };

        // This should not throw an exception - telemetry publishing is fire-and-forget
        await Client.PublishTelemetryAsync(nonExistentTwinId, telemetryData);

        // Assert - Wait for telemetry event (should still be generated)
        var receivedEvent = await TestSink.WaitForEventAsync(
            nonExistentTwinId,
            "Konnektr.IoT.Telemetry",
            TimeSpan.FromSeconds(10)
        );

        // The event should still be generated, but DataSchema might be null since we can't resolve the model
        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.IoT.Telemetry", receivedEvent.Type);
        Assert.Equal(nonExistentTwinId, receivedEvent.Subject);

        // Verify telemetry data is preserved
        var eventData = receivedEvent.Data as JsonObject;
        Assert.NotNull(eventData);
        Assert.Equal("18.5", eventData["temperature"]?.ToString());
        Assert.Equal("85", eventData["batteryLevel"]?.ToString());

        _output.WriteLine(
            $"Successfully captured telemetry event for non-existent twin: {nonExistentTwinId}"
        );
        _output.WriteLine($"Event ID: {receivedEvent.Id}");
        _output.WriteLine($"DataSchema: {receivedEvent.DataSchema?.ToString() ?? "null"}");
        _output.WriteLine($"Telemetry Data: {JsonSerializer.Serialize(eventData)}");
    }

    [Fact]
    public async Task PublishTelemetryAsync_MultipleTwins_ShouldCacheModelIds()
    {
        // Arrange - This test verifies that model ID caching works correctly across multiple twins
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlTemperatureSensor];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        // Create multiple twins with the same model
        var twinIds = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            var twinId = $"sensor_{i}_{Guid.NewGuid():N}";
            twinIds.Add(twinId);

            var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
                SampleData.TwinTemperatureSensor1
            );
            digitalTwin!.Id = twinId;
            digitalTwin.Contents["name"] = $"Sensor {i}";

            await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);
        }

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Publish telemetry for all twins rapidly (should benefit from caching)
        var tasks = twinIds.Select(
            async (twinId, index) =>
            {
                var telemetryData = new { temperature = 20.0 + index, sensorId = index };

                await Client.PublishTelemetryAsync(twinId, telemetryData);
            }
        );

        await Task.WhenAll(tasks);

        // Assert - Wait for all telemetry events
        await Task.Delay(3000); // Give time for all events to be processed

        var allEvents = TestSink
            .GetCapturedEvents()
            .Where(e => e.Type == "Konnektr.IoT.Telemetry")
            .ToList();

        Assert.True(
            allEvents.Count >= 3,
            $"Expected at least 3 telemetry events, got {allEvents.Count}"
        );

        // Verify each twin's telemetry event
        foreach (var (twinId, index) in twinIds.Select((id, i) => (id, i)))
        {
            var twinEvent = allEvents.FirstOrDefault(e => e.Subject == twinId);
            Assert.NotNull(twinEvent);

            // All should have the same model ID in DataSchema (cached)
            Assert.NotNull(twinEvent.DataSchema);
            Assert.Equal("dtmi:com:adt:dtsample:tempsensor;1", twinEvent.DataSchema.ToString());

            // Verify telemetry data
            var eventData = twinEvent.Data as JsonObject;
            Assert.NotNull(eventData);
            Assert.Equal((20.0 + index).ToString(), eventData["temperature"]?.ToString());
            Assert.Equal(index.ToString(), eventData["sensorId"]?.ToString());

            _output.WriteLine($"✓ Telemetry event verified for {twinId}");
        }

        _output.WriteLine($"Successfully verified model ID caching across {twinIds.Count} twins");
        _output.WriteLine($"All events have DataSchema: dtmi:com:adt:dtsample:tempsensor;1");
    }

    [Fact]
    public async Task PublishTelemetryAsync_WithTimestamp_ShouldPreserveEventTime()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlTemperatureSensor];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"time_sensor_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
            SampleData.TwinTemperatureSensor1
        );
        digitalTwin!.Id = uniqueTwinId;

        // Create the twin first
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Publish telemetry with custom timestamp
        var customTimestamp = DateTime.UtcNow.AddMinutes(-5); // 5 minutes ago
        var telemetryData = new { temperature = 28.0, measurementTime = customTimestamp };

        await Client.PublishTelemetryAsync(uniqueTwinId, telemetryData);

        // Assert - Wait for telemetry event
        var receivedEvent = await TestSink.WaitForEventAsync(
            uniqueTwinId,
            "Konnektr.IoT.Telemetry",
            TimeSpan.FromSeconds(10)
        );

        Assert.NotNull(receivedEvent);
        Assert.Equal("Konnektr.IoT.Telemetry", receivedEvent.Type);
        Assert.Equal(uniqueTwinId, receivedEvent.Subject);

        // Verify the event timestamp is within the expected range (when we published it)
        Assert.NotNull(receivedEvent.Time);
        var beforePublish = DateTime.UtcNow.AddMinutes(-1); // Allow 1 minute range for the test
        var afterPublish = DateTime.UtcNow;
        Assert.True(
            receivedEvent.Time >= beforePublish && receivedEvent.Time <= afterPublish,
            $"Event time {receivedEvent.Time:O} should be within reasonable range"
        );

        // Verify telemetry data
        var eventData = receivedEvent.Data as JsonObject;
        Assert.NotNull(eventData);
        Assert.Equal("28", eventData["temperature"]?.ToString());

        _output.WriteLine($"Successfully captured telemetry event with automatic timestamp");
        _output.WriteLine($"Event Time: {receivedEvent.Time:O}");
    }

    [Fact]
    public async Task UpdateDigitalTwinWithUserId_TrackLastUpdatedBy_ShouldIncludeUpdatedByInPropertyEvent()
    {
        // Arrange
        await _fixture.WaitForReplicationHealthy();

        string[] models = [SampleData.DtdlCrater];
        try
        {
            await Client.CreateModelsAsync(models);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Model already exists, ignore
        }

        var uniqueTwinId = $"crater_{Guid.NewGuid():N}";
        var digitalTwin = JsonSerializer.Deserialize<AgeDigitalTwins.Models.BasicDigitalTwin>(SampleData.TwinCrater);
        digitalTwin!.Id = uniqueTwinId;
        digitalTwin.Contents["diameter"] = 100.0;

        // Create the twin using the standard client (no userId)
        await Client.CreateOrReplaceDigitalTwinAsync(digitalTwin.Id, digitalTwin);

        // Clear events after creation
        TestSink.ClearEvents();

        // Act - Update the property using the client that has TrackLastUpdatedBy enabled,
        // passing a userId so lastUpdatedBy is written to property metadata
        const string testUserId = "test-user-abc123";
        digitalTwin.Contents["diameter"] = 250.0;
        await _fixture.ClientWithTrackLastUpdatedBy.CreateOrReplaceDigitalTwinAsync(
            digitalTwin.Id,
            digitalTwin,
            userId: testUserId
        );

        // Assert - wait for the property event and verify updatedBy is present
        // Poll until we see the diameter=250 property event (or timeout)
        CloudNative.CloudEvents.CloudEvent? diameterPropertyEvent = null;
        var endTime = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < endTime)
        {
            diameterPropertyEvent = TestSink
                .GetCapturedEvents()
                .FirstOrDefault(e =>
                {
                    var data = e.Data as JsonObject;
                    return e.Subject == uniqueTwinId
                        && e.Type == "Konnektr.Graph.Property.Event"
                        && data?["key"]?.ToString() == "diameter"
                        && data["value"]?.ToString() == "250";
                });
            if (diameterPropertyEvent is not null)
                break;
            await Task.Delay(100);
        }

        var allEvents = TestSink.GetCapturedEvents().ToList();

        Assert.NotNull(diameterPropertyEvent);

        var propertyEventData = diameterPropertyEvent.Data as JsonObject;
        Assert.NotNull(propertyEventData);
        Assert.Equal(uniqueTwinId, propertyEventData["id"]?.ToString());
        Assert.Equal("diameter", propertyEventData["key"]?.ToString());
        Assert.Equal("250", propertyEventData["value"]?.ToString());
        Assert.Equal(testUserId, propertyEventData["updatedBy"]?.ToString());

        _output.WriteLine(
            $"Successfully captured property event with updatedBy for {uniqueTwinId}"
        );
        _output.WriteLine($"updatedBy: {propertyEventData["updatedBy"]}");
    }

    #region GH #111 — cross-transaction ordering of rapid delete → recreate

    private const string RelLifecycleType = "Konnektr.Graph.Relationship.Lifecycle";
    private const string TwinLifecycleType = "Konnektr.Graph.Twin.Lifecycle";

    private static DateTime OrderingReadTimestamp(JsonObject body, DateTime fallback) =>
        body["timeStamp"] is JsonValue v && v.TryGetValue<DateTime>(out var ts) ? ts : fallback;

    private List<(DateTime Timestamp, string Action)> OrderingReadSeries(
        string subject,
        string eventType
    ) =>
        TestSink
            .GetCapturedEvents()
            .Where(e => e.Subject == subject && e.Type == eventType)
            .Select(e =>
            {
                var body = e.Data as JsonObject ?? new JsonObject();
                return (
                    Timestamp: OrderingReadTimestamp(body, e.Time!.Value.UtcDateTime),
                    Action: body["action"]?.ToString() ?? "?"
                );
            })
            .ToList();

    private static string OrderingDescribe(IEnumerable<(DateTime Timestamp, string Action)> series) =>
        string.Join(", ", series.Select(e => $"{e.Action}@{e.Timestamp:HH:mm:ss.ffffff}"));

    private async Task<List<(DateTime Timestamp, string Action)>> OrderingWaitForSeriesAsync(
        string subject,
        string eventType,
        int expected,
        TimeSpan timeout
    )
    {
        var endTime = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < endTime)
        {
            var events = OrderingReadSeries(subject, eventType);
            if (events.Count >= expected)
            {
                return events;
            }

            await Task.Delay(100);
        }

        var partial = OrderingReadSeries(subject, eventType);
        throw new TimeoutException(
            $"Expected {expected} '{eventType}' events for subject '{subject}' within "
                + $"{timeout.TotalSeconds:0}s but captured {partial.Count}. "
                + $"Arrival order so far: {OrderingDescribe(partial)}"
        );
    }

    /// <summary>
    /// Drains the queue up to and including the initial create event, so the cycles measured
    /// afterwards are the only events in the sink.
    ///
    /// The sink is fed asynchronously (the consumer polls every 100 ms), so clearing straight
    /// after the create returns would race: the initial Create can land in the sink AFTER the
    /// clear and then be read as the first Create of a measured cycle. Waiting for that event
    /// makes the baseline deterministic — the queue is FIFO, so nothing earlier is pending.
    /// </summary>
    private async Task OrderingDrainThroughInitialCreateAsync(string subject, string eventType)
    {
        var delivered = await TestSink.WaitForEventAsync(subject, eventType, TimeSpan.FromSeconds(30));
        Assert.True(
            delivered is not null,
            $"Initial create event for '{subject}' was never delivered, cannot establish a clean baseline"
        );
        TestSink.ClearEvents();
    }

    private async Task<(string SourceId, string TargetId)> OrderingCreateRoomAndSensorAsync()
    {
        // Created one at a time on purpose: a batch containing an already-existing model fails as
        // a whole, which would leave the other model missing.
        foreach (var model in new[] { SampleData.DtdlRoom, SampleData.DtdlTemperatureSensor })
        {
            try
            {
                await Client.CreateModelsAsync([model]);
            }
            catch (Exceptions.ModelAlreadyExistsException)
            {
                // Already present from an earlier test in this collection.
            }
        }

        var sourceTwinId = $"room_{Guid.NewGuid():N}";
        var targetTwinId = $"sensor_{Guid.NewGuid():N}";

        var sourceTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinRoom1);
        sourceTwin!.Id = sourceTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(sourceTwin.Id, sourceTwin);

        var targetTwin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinTemperatureSensor1);
        targetTwin!.Id = targetTwinId;
        await Client.CreateOrReplaceDigitalTwinAsync(targetTwin.Id, targetTwin);

        return (sourceTwinId, targetTwinId);
    }

    /// <summary>
    /// GH #111: a relationship deleted and re-created within milliseconds must emit its lifecycle
    /// events in operation order when sorted by TimeStamp.
    ///
    /// Operation order is Delete, Create, Delete, Create, ...; the TimeStamp-ascending stream must
    /// read exactly that. This is the invariant the documented DataHistory reconstruction depends on:
    /// <code>
    /// AdtRelationshipLifeCycleEvents
    /// | where TimeStamp &lt;= targetTime
    /// | summarize arg_max(TimeStamp, *) by Source, Target
    /// | where Action != 'Delete';
    /// </code>
    /// </summary>
    [Fact]
    public async Task RelationshipDeleteThenRecreate_ShouldEmitLifecycleEventsInTimeStampOrder()
    {
        await _fixture.WaitForReplicationHealthy();

        var (sourceTwinId, targetTwinId) = await OrderingCreateRoomAndSensorAsync();
        var relationshipId = $"rel_{Guid.NewGuid():N}";
        var subject = $"{sourceTwinId}/relationships/{relationshipId}";

        var relationship = new SdkBasicRelationship
        {
            Id = relationshipId,
            SourceId = sourceTwinId,
            TargetId = targetTwinId,
            Name = "rel_has_sensors",
        };

        const int cycles = 3;
        await Client.CreateOrReplaceRelationshipAsync(sourceTwinId, relationshipId, relationship);
        await OrderingDrainThroughInitialCreateAsync(subject, RelLifecycleType);

        for (var i = 0; i < cycles; i++)
        {
            await Client.DeleteRelationshipAsync(sourceTwinId, relationshipId);
            await Task.Delay(5);
            await Client.CreateOrReplaceRelationshipAsync(sourceTwinId, relationshipId, relationship);
            if (i < cycles - 1)
            {
                await Task.Delay(5);
            }
        }

        var arrival = await OrderingWaitForSeriesAsync(
            subject,
            RelLifecycleType,
            expected: cycles * 2,
            timeout: TimeSpan.FromSeconds(30)
        );

        var series = arrival.OrderBy(e => e.Timestamp).ToList();

        _output.WriteLine($"Relationship '{subject}' lifecycle series");
        _output.WriteLine($"  arrival order : {OrderingDescribe(arrival)}");
        _output.WriteLine($"  TimeStamp asc : {OrderingDescribe(series)}");

        var expected = new List<string>();
        for (var i = 0; i < cycles; i++)
        {
            expected.Add("Delete");
            expected.Add("Create");
        }

        Assert.Equal(expected, series.Select(e => e.Action).ToList());

        for (var i = 1; i < series.Count; i++)
        {
            Assert.True(
                series[i].Timestamp > series[i - 1].Timestamp,
                $"Event {i} ({series[i].Action} @{ series[i].Timestamp:O}) must be strictly later than "
                    + $"event {i - 1} ({series[i - 1].Action} @{ series[i - 1].Timestamp:O})"
            );
        }
    }

    /// <summary>
    /// GH #111 (acceptance criterion 4): a delete and an insert of the SAME relationship inside ONE
    /// transaction. The insert branch replaces the dictionary entry for the key, so the pending
    /// Delete event could be silently dropped and Data History would never learn the relationship
    /// existed.
    ///
    /// <c>CreateOrReplaceRelationshipAsync</c> uses MERGE, so this shape is not reachable through
    /// that API — it is exercised here with raw Cypher to pin the behaviour down.
    /// </summary>
    [Fact]
    public async Task DeleteAndInsertInSameTransaction_ShouldEmitBothLifecycleEvents()
    {
        await _fixture.WaitForReplicationHealthy();

        var (sourceTwinId, targetTwinId) = await OrderingCreateRoomAndSensorAsync();
        var relationshipId = $"rel_{Guid.NewGuid():N}";
        var subject = $"{sourceTwinId}/relationships/{relationshipId}";

        var relationship = new SdkBasicRelationship
        {
            Id = relationshipId,
            SourceId = sourceTwinId,
            TargetId = targetTwinId,
            Name = "rel_has_sensors",
        };

        await Client.CreateOrReplaceRelationshipAsync(sourceTwinId, relationshipId, relationship);
        await OrderingDrainThroughInitialCreateAsync(subject, RelLifecycleType);

        await using (var connection = await Client.GetDataSource().OpenConnectionAsync())
        {
            await using var transaction = await connection.BeginTransactionAsync();
            var edgeName = $"rel_{Guid.NewGuid():N}";

            await using (var delete = connection.CreateCypherCommand(
                Client.GetGraphName(),
                "MATCH (:Twin {`$dtId`: $sourceId})-[rel {`$relationshipId`: $relId}]->(:Twin) DELETE rel RETURN COUNT(rel) AS deletedCount",
                new Dictionary<string, object?> { { "sourceId", sourceTwinId }, { "relId", relationshipId } }
            ))
            {
                delete.Transaction = transaction;
                await using var reader = await delete.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync(), "DELETE matched no relationship to remove");
            }

            await using (var insert = connection.CreateCypherCommand(
                Client.GetGraphName(),
                "MATCH (s:Twin {`$dtId`: $sourceId}),(t:Twin {`$dtId`: $targetId}) CREATE (s)-[rel:"
                    + edgeName
                    + " {`$relationshipId`: $relId,`$sourceId`: $sourceId,`$targetId`: $targetId,`$relationshipName`: $relName}]->(t) RETURN rel",
                new Dictionary<string, object?>
                {
                    { "sourceId", sourceTwinId },
                    { "targetId", targetTwinId },
                    { "relId", relationshipId },
                    { "relName", relationship.Name },
                }
            ))
            {
                insert.Transaction = transaction;
                await using var reader = await insert.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync(), "INSERT did not create the relationship");
            }

            await transaction.CommitAsync();
        }

        var arrival = await OrderingWaitForSeriesAsync(
            subject,
            RelLifecycleType,
            expected: 2,
            timeout: TimeSpan.FromSeconds(30)
        );

        _output.WriteLine($"Same-transaction delete+insert '{subject}':");
        _output.WriteLine($"  arrival order : {OrderingDescribe(arrival)}");

        Assert.Equal(
            new List<string> { "Delete", "Create" },
            arrival.OrderBy(e => e.Timestamp).Select(e => e.Action).ToList()
        );

        // Nothing else may follow: if the insert were overwriting the pending delete entry, the
        // count would settle at 1 (delete lost) or keep growing.
        await Task.Delay(1000);
        var settled = OrderingReadSeries(subject, RelLifecycleType);
        _output.WriteLine($"  after settle   : {OrderingDescribe(settled)}");
        Assert.Equal(2, settled.Count);
    }

    /// <summary>
    /// GH #111: the same invariant for twins, which the reporter expected to be affected too.
    /// </summary>
    [Fact]
    public async Task TwinDeleteThenRecreate_ShouldEmitLifecycleEventsInTimeStampOrder()
    {
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCrater]);
        }
        catch (Exceptions.ModelAlreadyExistsException)
        {
            // Already present from an earlier test in this collection.
        }

        var twinId = $"crater_{Guid.NewGuid():N}";
        var twin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater);
        twin!.Id = twinId;

        const int cycles = 3;
        await Client.CreateOrReplaceDigitalTwinAsync(twin.Id, twin);
        await OrderingDrainThroughInitialCreateAsync(twinId, TwinLifecycleType);

        for (var i = 0; i < cycles; i++)
        {
            await Client.DeleteDigitalTwinAsync(twin.Id);
            await Task.Delay(5);
            await Client.CreateOrReplaceDigitalTwinAsync(twin.Id, twin);
            if (i < cycles - 1)
            {
                await Task.Delay(5);
            }
        }

        var arrival = await OrderingWaitForSeriesAsync(
            twinId,
            TwinLifecycleType,
            expected: cycles * 2,
            timeout: TimeSpan.FromSeconds(30)
        );

        var series = arrival.OrderBy(e => e.Timestamp).ToList();

        _output.WriteLine($"Twin '{twinId}' lifecycle series");
        _output.WriteLine($"  arrival order : {OrderingDescribe(arrival)}");
        _output.WriteLine($"  TimeStamp asc : {OrderingDescribe(series)}");

        var expected = new List<string>();
        for (var i = 0; i < cycles; i++)
        {
            expected.Add("Delete");
            expected.Add("Create");
        }

        Assert.Equal(expected, series.Select(e => e.Action).ToList());

        for (var i = 1; i < series.Count; i++)
        {
            Assert.True(
                series[i].Timestamp > series[i - 1].Timestamp,
                $"Event {i} ({series[i].Action} @{ series[i].Timestamp:O}) must be strictly later than "
                    + $"event {i - 1} ({series[i - 1].Action} @{ series[i - 1].Timestamp:O})"
            );
        }
    }

    #endregion

    #region GH #129 — opt-in property Delete events on twin/relationship deletion

    private const string PropertyEventType = "Konnektr.Graph.Property.Event";

    private const string DtdlIssue129Room = """
        {
          "@context": "dtmi:dtdl:context;3",
          "@id": "dtmi:com:example:issue129:Room;1",
          "@type": "Interface",
          "contents": [
            { "@type": "Property", "name": "name", "schema": "string" },
            {
              "@type": "Relationship",
              "name": "has",
              "properties": [ { "@type": "Property", "name": "weight", "schema": "double" } ]
            }
          ]
        }
        """;

    private const string DtdlIssue129Sensor = """
        {
          "@context": "dtmi:dtdl:context;3",
          "@id": "dtmi:com:example:issue129:Sensor;1",
          "@type": "Interface",
          "contents": [ { "@type": "Property", "name": "name", "schema": "string" } ]
        }
        """;

    private static JsonObject? PropertyRow(CloudEvent cloudEvent) => cloudEvent.Data as JsonObject;

    private List<(CloudEvent Event, JsonObject Data)> ReadPropertyRows(
        Func<JsonObject, bool> predicate
    ) =>
        TestSink
            .GetCapturedEvents()
            .Where(e => e.Type == PropertyEventType && PropertyRow(e) is not null)
            .Select(e => (Event: e, Data: PropertyRow(e)!))
            .Where(x => predicate(x.Data))
            .ToList();

    private async Task<List<(CloudEvent Event, JsonObject Data)>> WaitForPropertyRowsAsync(
        Func<JsonObject, bool> predicate,
        int expected,
        TimeSpan timeout
    )
    {
        var endTime = DateTime.UtcNow.Add(timeout);
        List<(CloudEvent Event, JsonObject Data)> rows;
        do
        {
            rows = ReadPropertyRows(predicate);
            if (rows.Count >= expected)
            {
                return rows;
            }
            await Task.Delay(100);
        } while (DateTime.UtcNow < endTime);

        return rows;
    }

    private async Task<(CloudEvent Event, JsonObject Data)> WaitForLifecycleRowAsync(
        string subject,
        string eventType,
        string action,
        TimeSpan timeout
    )
    {
        var endTime = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < endTime)
        {
            var matches = TestSink
                .GetCapturedEvents()
                .Where(e => e.Subject == subject && e.Type == eventType)
                .Select(e => (Event: e, Data: PropertyRow(e)))
                .Where(x => x.Data?["action"]?.ToString() == action)
                .ToList();
            if (matches.Count > 0)
            {
                return (matches[0].Event, matches[0].Data!);
            }
            await Task.Delay(100);
        }

        throw new TimeoutException(
            $"No {eventType} '{action}' row for '{subject}' arrived within {timeout.TotalSeconds}s"
        );
    }

    private static DateTime RowTimestamp(JsonObject data) =>
        data["timeStamp"]!.GetValue<DateTime>();

    /// <summary>
    /// GH #129 acceptance criterion: with the opt-in flag on, a twin delete emits one property
    /// <c>Delete</c> row per property in addition to the lifecycle <c>Delete</c>, and every row
    /// carries the delete transaction's TimeStamp.
    /// </summary>
    [Fact]
    public async Task TwinDelete_EmitsOnePropertyDeletePerProperty_SharingTheDeleteTimestamp()
    {
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCrater]);
        }
        catch (Exceptions.ModelAlreadyExistsException) { }

        var twinId = $"crater_{Guid.NewGuid():N}";
        var twin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater)!;
        twin.Id = twinId;
        twin.Contents["diameter"] = 100.0;
        twin.Contents["depth"] = 25.0;

        await Client.CreateOrReplaceDigitalTwinAsync(twin.Id, twin);
        await OrderingDrainThroughInitialCreateAsync(twinId, TwinLifecycleType);

        await Client.DeleteDigitalTwinAsync(twin.Id);

        var (_, lifecycleData) = await WaitForLifecycleRowAsync(
            twinId,
            TwinLifecycleType,
            "Delete",
            TimeSpan.FromSeconds(30)
        );
        var rows = await WaitForPropertyRowsAsync(
            data => data["id"]?.ToString() == twinId && data["action"]?.ToString() == "Delete",
            expected: 2,
            TimeSpan.FromSeconds(30)
        );

        foreach (var row in rows)
        {
            _output.WriteLine($"Property delete row: {row.Data.ToJsonString()}");
        }

        Assert.Equal(
            new[] { "depth", "diameter" },
            rows.Select(r => r.Data["key"]!.ToString()!).OrderBy(k => k)
        );

        var deleteTimestamp = RowTimestamp(lifecycleData);
        foreach (var (_, data) in rows)
        {
            Assert.Equal("Delete", data["action"]?.ToString());
            Assert.Equal("dtmi:com:contoso:Crater;1", data["modelId"]?.ToString());
            Assert.True(
                RowTimestamp(data) == deleteTimestamp,
                $"Property row for '{data["key"]}' carries {RowTimestamp(data):O}, "
                    + $"the delete transaction carried {deleteTimestamp:O}"
            );
        }

        var diameter = rows.Single(r => r.Data["key"]!.ToString() == "diameter").Data;
        Assert.Equal(100.0, Convert.ToDouble(diameter["value"]!.ToJsonString()));
        Assert.Equal("Delete", diameter["action"]?.ToString());
    }

    /// <summary>
    /// GH #129, the reported defect: a twin re-created with the same id must not inherit the
    /// previous incarnation's property values. Resolving the latest row per (Id, Key) must yield
    /// <c>Delete</c> for the property the re-created twin does not set, and the re-create's
    /// <c>Create</c> for the one it does.
    /// </summary>
    [Fact]
    public async Task TwinDeleteThenRecreateWithFewerProperties_LatestRowPerKeyTerminatesTheDroppedOne()
    {
        await _fixture.WaitForReplicationHealthy();

        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlCrater]);
        }
        catch (Exceptions.ModelAlreadyExistsException) { }

        var twinId = $"crater_{Guid.NewGuid():N}";
        var twin = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater)!;
        twin.Id = twinId;
        twin.Contents["diameter"] = 100.0;
        twin.Contents["depth"] = 25.0;

        await Client.CreateOrReplaceDigitalTwinAsync(twin.Id, twin);
        await OrderingDrainThroughInitialCreateAsync(twinId, TwinLifecycleType);

        await Client.DeleteDigitalTwinAsync(twin.Id);
        await Task.Delay(5);

        // Re-create the same id with only ONE of its two properties.
        var recreated = JsonSerializer.Deserialize<SdkBasicDigitalTwin>(SampleData.TwinCrater)!;
        recreated.Id = twinId;
        recreated.Contents.Clear();
        recreated.Contents["diameter"] = 100.0;
        await Client.CreateOrReplaceDigitalTwinAsync(recreated.Id, recreated);

        var recreateLifecycle = await WaitForLifecycleRowAsync(
            twinId,
            TwinLifecycleType,
            "Create",
            TimeSpan.FromSeconds(30)
        );
        var recreateTimestamp = RowTimestamp(recreateLifecycle.Data);

        // Two rows for the delete (diameter, depth) plus the re-create's own Create row.
        var rows = await WaitForPropertyRowsAsync(
            data => data["id"]?.ToString() == twinId,
            expected: 3,
            TimeSpan.FromSeconds(30)
        );
        await Task.Delay(1000);
        rows = ReadPropertyRows(data => data["id"]?.ToString() == twinId);

        foreach (var row in rows)
        {
            _output.WriteLine(
                $"  {row.Event.Time:O} {row.Data["action"]}:{row.Data["key"]} = {row.Data["value"]}"
            );
        }

        // The documented LatestPropertyValues pattern: arg_max(TimeStamp, *) by Id, Key.
        var latest = rows.GroupBy(r => r.Data["key"]!.ToString()!)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => RowTimestamp(r.Data)).First().Data
            );

        Assert.Equal(2, latest.Count);
        Assert.Equal("Delete", latest["depth"]["action"]?.ToString());
        Assert.Equal("Create", latest["diameter"]["action"]?.ToString());
        Assert.True(
            RowTimestamp(latest["diameter"]) > RowTimestamp(latest["depth"]),
            "The re-create's Create row must be strictly newer than the delete's rows"
        );
        Assert.Equal(recreateTimestamp, RowTimestamp(latest["diameter"]));
    }

    /// <summary>
    /// GH #129 acceptance criterion for relationships: the operating contract is
    /// delete-the-relationships-first, so each relationship delete is its own event and its own
    /// property <c>Delete</c> rows — nothing may rely on an implicit cascade from a twin delete.
    /// The stream must read: edge lifecycle <c>Delete</c> + one property <c>Delete</c> per edge
    /// property, then (after the twin is deleted) the twin's lifecycle <c>Delete</c> + one per
    /// twin property, in that TimeStamp order, with nothing emitted twice.
    /// </summary>
    [Fact]
    public async Task RelationshipThenTwinDelete_EmitsPropertyDeletesInOperationOrder()
    {
        await _fixture.WaitForReplicationHealthy();

        foreach (var model in new[] { DtdlIssue129Room, DtdlIssue129Sensor })
        {
            try
            {
                await Client.CreateModelsAsync([model]);
            }
            catch (Exceptions.ModelAlreadyExistsException) { }
        }

        var sourceId = $"issue129room_{Guid.NewGuid():N}";
        var targetId = $"issue129sensor_{Guid.NewGuid():N}";
        var relationshipId = $"rel_{Guid.NewGuid():N}";
        var relationshipSubject = $"{sourceId}/relationships/{relationshipId}";

        await Client.CreateOrReplaceDigitalTwinAsync(
            sourceId,
            JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
                $$"""{"$dtId": "{{sourceId}}", "$metadata": {"$model": "dtmi:com:example:issue129:Room;1"}, "name": "Room"}"""
            )!
        );
        await Client.CreateOrReplaceDigitalTwinAsync(
            targetId,
            JsonSerializer.Deserialize<SdkBasicDigitalTwin>(
                $$"""{"$dtId": "{{targetId}}", "$metadata": {"$model": "dtmi:com:example:issue129:Sensor;1"}, "name": "Sensor"}"""
            )!
        );

        await Client.CreateOrReplaceRelationshipAsync(
            sourceId,
            relationshipId,
            new SdkBasicRelationship
            {
                Id = relationshipId,
                SourceId = sourceId,
                TargetId = targetId,
                Name = "has",
                Properties = { ["weight"] = 5.0 },
            }
        );

        await OrderingDrainThroughInitialCreateAsync(sourceId, TwinLifecycleType);
        TestSink.ClearEvents();

        // Contract: the edges go first. AGE rejects a plain DELETE of a still-connected
        // vertex, so this is the only supported order.
        await Client.DeleteRelationshipAsync(sourceId, relationshipId);

        var (_, relationshipDeleteData) = await WaitForLifecycleRowAsync(
            relationshipSubject,
            RelLifecycleType,
            "Delete",
            TimeSpan.FromSeconds(30)
        );
        var edgePropertyRows = await WaitForPropertyRowsAsync(
            data =>
                data["relationshipId"]?.ToString() == relationshipId
                && data["action"]?.ToString() == "Delete",
            expected: 1,
            TimeSpan.FromSeconds(30)
        );

        var weight = Assert.Single(edgePropertyRows);
        Assert.Equal("weight", weight.Data["key"]?.ToString());
        Assert.Equal("Delete", weight.Data["action"]?.ToString());
        Assert.Equal(5.0, Convert.ToDouble(weight.Data["value"]!.ToJsonString()));
        Assert.Equal(sourceId, weight.Data["id"]?.ToString());
        Assert.Equal(targetId, weight.Data["relationshipTarget"]?.ToString());
        Assert.Equal(relationshipSubject, weight.Event.Subject);
        _output.WriteLine($"Edge property delete row: {weight.Data.ToJsonString()}");

        // The edge rows belong to the relationship's transaction, so they are a tight cluster
        // around its lifecycle Delete — measured NOT bit-identical (the per-row ServerClock of a
        // pgoutput message is not the transaction's commit stamp), which is why this asserts a
        // window rather than equality.
        Assert.True(
            (RowTimestamp(weight.Data) - RowTimestamp(relationshipDeleteData)).Duration()
                < TimeSpan.FromMilliseconds(50),
            "The edge property Delete must sit in the relationship delete's transaction window"
        );

        // Only now may the twin go.
        await Client.DeleteDigitalTwinAsync(sourceId);

        var (_, twinDeleteData) = await WaitForLifecycleRowAsync(
            sourceId,
            TwinLifecycleType,
            "Delete",
            TimeSpan.FromSeconds(30)
        );
        var twinPropertyRows = await WaitForPropertyRowsAsync(
            data =>
                data["id"]?.ToString() == sourceId
                && data["action"]?.ToString() == "Delete"
                && string.IsNullOrEmpty(data["relationshipId"]?.ToString()),
            expected: 1,
            TimeSpan.FromSeconds(30)
        );

        var nameRow = Assert.Single(twinPropertyRows);
        Assert.Equal("name", nameRow.Data["key"]?.ToString());
        Assert.Equal("Room", nameRow.Data["value"]?.ToString());
        Assert.Equal(sourceId, nameRow.Event.Subject);

        // Operation order survives in TimeStamp order: edges before the twin.
        Assert.True(
            RowTimestamp(relationshipDeleteData) < RowTimestamp(twinDeleteData),
            $"relationship delete {RowTimestamp(relationshipDeleteData):O} must precede the twin "
                + $"delete {RowTimestamp(twinDeleteData):O}"
        );
        Assert.True(RowTimestamp(weight.Data) < RowTimestamp(nameRow.Data));

        // Nothing is emitted twice: after settling, still one edge row and one twin-property row.
        await Task.Delay(1000);
        var settled = ReadPropertyRows(data =>
            data["action"]?.ToString() == "Delete"
            && (
                data["relationshipId"]?.ToString() == relationshipId
                || data["id"]?.ToString() == sourceId
            )
        );
        Assert.Equal(2, settled.Count);
    }

    #endregion
}
