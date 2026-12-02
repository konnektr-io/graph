using System.Text.Json;
using System.Text.Json.Nodes;
using AgeDigitalTwins.Exceptions;
using Azure.DigitalTwins.Core;
using Json.More;
using Json.Patch;
using Json.Pointer;
using Npgsql;
using Npgsql.Age;
using Xunit.Abstractions;

namespace AgeDigitalTwins.Test;

[Trait("Category", "Integration")]
public class DigitalTwinsTests : TestBase
{
    private readonly ITestOutputHelper _output;

    public DigitalTwinsTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task CreateOrReplaceDigitalTwinAsync_BasicDigitalTwin_CreatedAndReadable()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        Assert.NotNull(createdTwin);
        Assert.Equal(digitalTwin.Id, createdTwin.Id);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);

        // Read it again with a different method, should have the same etag
        var readTwin2 = await Client.GetDigitalTwinAsync<JsonDocument>(readTwin.Id);
        Assert.NotNull(readTwin2);
        Assert.Equal(digitalTwin.Id, readTwin2.RootElement.GetProperty("$dtId").GetString());
        Assert.Equal(
            readTwin2.RootElement.GetProperty("$etag").GetString(),
            readTwin.ETag.ToString()
        );
    }

    [Fact]
    public async Task CreateOrReplaceDigitalTwinAsync_BasicDigitalTwinWithWeirdcharacters_CreatedAndReadable()
    {
        // Load required models
        string[] models = [SampleData.DtdlRoom];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        string digitalTwinString =
            @"{
                ""$dtId"": ""room123456"",
                ""$metadata"": {
                    ""$model"": ""dtmi:com:adt:dtsample:room;1""
                },
                ""name"": ""Crater 1"",
                ""description"": ""A 'description' \""with a\n\rfew weird 👽 '/\\characters.""
            }";

        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(digitalTwinString);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        Assert.NotNull(createdTwin);
        Assert.Equal(digitalTwin.Id, createdTwin.Id);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
    }

    [Fact]
    public async Task CreateOrReplaceDigitalTwinAsync_NoModel_ThrowsArgumentException()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = @"{""$dtId"": ""nomodeltwin"", ""test"": ""test""}";

        await Assert.ThrowsAsync<ArgumentException>(
            () => Client.CreateOrReplaceDigitalTwinAsync("nomodeltwin", digitalTwin)
        );
    }

    [Fact]
    public async Task CreateOrReplaceDigitalTwinAsync_InvalidModel_ThrowsModelNotFoundException()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin =
            @"{""$dtId"": ""modelnotfoundtwin"", ""$metadata"": {""$model"": ""dtmi:com:notfound;1""}, ""test"": ""test""}";

        await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.CreateOrReplaceDigitalTwinAsync("modelnotfoundtwin", digitalTwin)
        );
    }

    [Fact]
    public async Task CreateOrReplaceDigitalTwinAsync_InvalidProperty_ValidationFailedException()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin =
            @"{
            ""$dtId"": ""invalidtwin"", 
            ""$metadata"": {""$model"": ""dtmi:com:contoso:Crater;1""}, 
            ""test"": ""test"", 
            ""diameter"": ""foo""
        }";

        var exception = await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.CreateOrReplaceDigitalTwinAsync("invalidtwin", digitalTwin)
        );

        Assert.Contains("test", exception.Message);
        Assert.Contains("diameter", exception.Message);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_AddOperationPrimitive_Updated()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""add"", ""path"": ""/diameter"", ""value"": 200}]"
        )!;
        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.Equal(
            (double)200,
            ((JsonElement)readTwin.Contents["diameter"]).TryGetDouble(out double diameter)
                ? diameter
                : 0
        );
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_RemoveOperationPrimitive_Updated()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""remove"", ""path"": ""/diameter""}]"
        )!;
        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.DoesNotContain("diameter", readTwin.Contents);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_MultipleOperations_Updated()
    {
        // Load required models
        string[] models =
        [
            SampleData.DtdlCelestialBody,
            SampleData.DtdlPlanet,
            SampleData.DtdlCrater,
        ];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinPlanetEarth);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        string sJsonPatch =
            @"[
            {
                ""op"": ""replace"",
                ""path"": ""/name"",
                ""value"": ""Earth 2""
            },
            {
                ""op"": ""add"",
                ""path"": ""/mass"",
                ""value"": 5.972E18
            }
        ]";

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(sJsonPatch)!;
        await Client.UpdateDigitalTwinAsync(createdTwin!.Id, jsonPatch);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(createdTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.Equal("Earth 2", readTwin.Contents["name"].ToString());
        Assert.Equal(5.972E18, ((JsonElement)readTwin.Contents["mass"]).GetDouble());
        Assert.NotNull(readTwin.LastUpdatedOn);
        Assert.Equal(
            readTwin.LastUpdatedOn,
            readTwin.Metadata.PropertyMetadata["name"].LastUpdatedOn
        );
    }

    [Fact]
    public async Task UpdateDigitalTwinsAsync_WithObject_UpdatedAndReadable()
    {
        // Load required models
        string[] models = [SampleData.DtdlRoom];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinRoom1);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        // Patch with object
        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""add"", ""path"": ""/dimensions"", ""value"": {
                    ""length"": 6.0,
                    ""width"": 5.0,
                    ""height"": 3
                }},
                {""op"": ""remove"", ""path"": ""/humidity""}]"
        )!;
        await Client.UpdateDigitalTwinAsync(createdTwin!.Id, jsonPatch);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(createdTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.Equal(
            (double)6.0,
            ((JsonElement)readTwin.Contents["dimensions"]).GetProperty("length").GetDouble()
        );
        Assert.Equal(
            (double)5.0,
            ((JsonElement)readTwin.Contents["dimensions"]).GetProperty("width").GetDouble()
        );
        Assert.False(readTwin.Contents.ContainsKey("humidity"));

        // Now patch nested property
        jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""replace"", ""path"": ""/dimensions/length"", ""value"": 7.0}]"
        )!;
        await Client.UpdateDigitalTwinAsync(readTwin!.Id, jsonPatch);

        // Read digital twin
        var secondReadTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(readTwin.Id);
        Assert.NotNull(secondReadTwin);
        Assert.Equal(digitalTwin.Id, secondReadTwin.Id);
        Assert.Equal(
            (double)7.0,
            ((JsonElement)secondReadTwin.Contents["dimensions"]).GetProperty("length").GetDouble()
        );
        Assert.Equal(
            (double)5.0,
            ((JsonElement)secondReadTwin.Contents["dimensions"]).GetProperty("width").GetDouble()
        );
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_ReplaceNewProperty_ShouldFail()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""replace"", ""path"": ""/temperature"", ""value"": 10}]"
        )!;

        var exception = await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch)
        );

        Assert.Contains("temperature", exception.Message);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_RemoveNewProperty_ShouldFail()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""remove"", ""path"": ""/temperature""}]"
        )!;

        var exception = await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch)
        );

        Assert.Contains("temperature", exception.Message);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_SourceTime_Updated()
    {
        // Load required models
        string[] models =
        [
            SampleData.DtdlCelestialBody,
            SampleData.DtdlPlanet,
            SampleData.DtdlCrater,
        ];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinPlanetEarth);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        Assert.NotNull(createdTwin);
        Assert.Equal(digitalTwin.Id, createdTwin.Id);

        var now = DateTime.UtcNow;
        var nowString = now.ToString("o");

        JsonPatch jsonPatch =
            new(
                PatchOperation.Add(JsonPointer.Parse("/name"), "Earth 3"),
                PatchOperation.Add(JsonPointer.Parse("/$metadata/name/sourceTime"), nowString)
            );

        await Client.UpdateDigitalTwinAsync(createdTwin.Id, jsonPatch);

        // Read digital twin
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(createdTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.Equal("Earth 3", readTwin.Contents["name"].ToString());
        Assert.True(
            (now - readTwin.Metadata.PropertyMetadata["name"].SourceTime) < TimeSpan.FromSeconds(1)
        );
        Assert.Equal(now, readTwin.Metadata.PropertyMetadata["name"].SourceTime);
    }

    /* [Fact]
    public async Task UpdateDigitalTwinAsync_RemoveAlreadyRemovedProperty_ThrowsException()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""remove"", ""path"": ""/diameter""}]"
        )!;
        // Remove first time
        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);
        // Second removal should fail
        var exception = await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch)
        );
    } */

    [Fact]
    public async Task UpdateDigitalTwinAsync_AddOperationInvalidProperty_ThrowsValidationException()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""add"", ""path"": ""/invalidProperty"", ""value"": ""foo""}]"
        )!;

        var exception = await Assert.ThrowsAsync<ValidationFailedException>(
            () => Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch)
        );

        Assert.Contains("invalidProperty", exception.Message);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_AddQueryWithSpecialCharacters_Updated()
    {
        // Load required models
        string[] models = [SampleData.DtdlQueryable];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinQueryable);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        // The query string with special characters that need proper escaping
        string queryValue =
            "MATCH (current:Twin)-[*1..2]->(T:Twin) WHERE current['$dtId']= '@_selectedAssessementGroupId' AND (digitaltwins.is_of_model(T,'dtmi:com:konnektr:Asset;1')) RETURN T.$dtId as Id, T.name as Name  ORDER BY Name ASC";

        // Create JSON patch - the JsonPatch library should handle the escaping
        JsonPatch jsonPatch = new(PatchOperation.Add(JsonPointer.Parse("/query"), queryValue));

        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);

        // Read digital twin to verify the query was added correctly
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.True(readTwin.Contents.ContainsKey("query"));

        // Verify the query value is exactly what we set (no escaping issues)
        string actualQuery = readTwin.Contents["query"].ToString()!;
        Assert.Equal(queryValue, actualQuery);

        // Verify specific characters are preserved
        Assert.Contains("'$dtId'", actualQuery);
        Assert.Contains("'@_selectedAssessementGroupId'", actualQuery);
        Assert.Contains("'dtmi:com:konnektr:Asset;1'", actualQuery);
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_AddQueryWithSpecialCharacters_JsonDeserialization()
    {
        // Load required models
        string[] models = [SampleData.DtdlQueryable];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinQueryable);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        // Test with JsonSerializer.Deserialize approach to see if escaping is the issue
        string jsonPatchString =
            @"[{
            ""op"": ""add"",
            ""path"": ""/query"",
            ""value"": ""MATCH (current:Twin)-[*1..2]->(T:Twin) WHERE current['$dtId']= '@_selectedAssessementGroupId' AND (digitaltwins.is_of_model(T,'dtmi:com:konnektr:Asset;1')) RETURN T.$dtId as Id, T.name as Name  ORDER BY Name ASC""
        }]";

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(jsonPatchString)!;

        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);

        // Read digital twin to verify the query was added correctly
        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(digitalTwin.Id, readTwin.Id);
        Assert.True(readTwin.Contents.ContainsKey("query"));

        // Verify the query value is correctly stored
        string actualQuery = readTwin.Contents["query"].ToString()!;
        string expectedQuery =
            "MATCH (current:Twin)-[*1..2]->(T:Twin) WHERE current['$dtId']= '@_selectedAssessementGroupId' AND (digitaltwins.is_of_model(T,'dtmi:com:konnektr:Asset;1')) RETURN T.$dtId as Id, T.name as Name  ORDER BY Name ASC";
        Assert.Equal(expectedQuery, actualQuery);

        // Check for proper handling of single quotes and special characters
        Assert.Contains("'$dtId'", actualQuery);
        Assert.Contains("'@_selectedAssessementGroupId'", actualQuery);
        Assert.Contains("'dtmi:com:konnektr:Asset;1'", actualQuery);
    }

    [Fact(Skip = "Azure SDK's DigitalTwinMetadataJsonConverter throws on $lastUpdatedBy in metadata. TrackLastUpdatedBy requires custom converters (see AgeDigitalTwins SDK) or raw JSON access via API.")]
    public async Task TrackLastUpdatedBy_CreateTwinWithUserId_StoresLastUpdatedByInMetadata()
    {
        var trackedClient = new AgeDigitalTwinsClient(
            Client.GetDataSource(),
            new AgeDigitalTwinsClientOptions
            {
                GraphName = Client.GetGraphName(),
                ModelCacheExpiration = TimeSpan.Zero,
                TrackLastUpdatedBy = true,
            }
        );

        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await trackedClient.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin,
            userId: "test-user-id"
        );

        Assert.NotNull(createdTwin);

        var rawTwin = await trackedClient.GetDigitalTwinAsync<JsonObject>(digitalTwin.Id);
        Assert.NotNull(rawTwin);

        Assert.False(rawTwin.ContainsKey("$lastUpdatedBy"), "$lastUpdatedBy should not be at the root level");

        Assert.True(rawTwin.TryGetPropertyValue("$metadata", out JsonNode? metadataNode));
        var metadata = metadataNode!.AsObject();
        Assert.True(metadata.ContainsKey("$lastUpdatedBy"), "$lastUpdatedBy should be inside $metadata");
        Assert.Equal("test-user-id", metadata["$lastUpdatedBy"]!.GetValue<string>());
    }

    [Fact(Skip = "Azure SDK's DigitalTwinMetadataJsonConverter throws on $lastUpdatedBy in metadata. Use API-level tests with JsonDocument or custom DTOs for TrackLastUpdatedBy scenarios.")]
    public async Task TrackLastUpdatedBy_PatchTwinWithUserId_ShouldNotFailOnMetadataField()
    {
        var trackedClient = new AgeDigitalTwinsClient(
            Client.GetDataSource(),
            new AgeDigitalTwinsClientOptions
            {
                GraphName = Client.GetGraphName(),
                ModelCacheExpiration = TimeSpan.Zero,
                TrackLastUpdatedBy = true,
            }
        );

        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await trackedClient.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin,
            userId: "test-user-id"
        );

        Assert.NotNull(createdTwin);

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""replace"", ""path"": ""/diameter"", ""value"": 200}]"
        )!;

        await trackedClient.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch, userId: "test-user-id");

        var readTwin = await trackedClient.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(200, ((JsonElement)readTwin.Contents["diameter"]).GetDouble());
    }

    [Fact(Skip = "Azure SDK's DigitalTwinMetadataJsonConverter throws on $lastUpdatedBy in metadata. Use API-level tests with JsonDocument or custom DTOs for TrackLastUpdatedBy scenarios.")]
    public async Task TrackLastUpdatedBy_PollutedTwin_PatchShouldSucceed()
    {
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create a twin with $lastUpdatedBy at root (simulating pre-fix pollution)
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );
        Assert.NotNull(createdTwin);

        // Manually inject $lastUpdatedBy at root level using raw Cypher
        string graphName = Client.GetGraphName();
        await using var conn = await Client.GetDataSource().OpenConnectionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
SELECT * FROM cypher('{graphName}', $$
    MATCH (t:Twin {{`$dtId`: '{digitalTwin.Id}'}})
    SET t.`$lastUpdatedBy` = 'polluted-user'
    RETURN t
$$) AS (result agtype);";
        await cmd.ExecuteNonQueryAsync();

        // Now verify the polluted state
        var pollutedTwin = await Client.GetDigitalTwinAsync<JsonObject>(digitalTwin.Id);
        Assert.NotNull(pollutedTwin);
        Assert.True(pollutedTwin.ContainsKey("$lastUpdatedBy"), "Precondition: $lastUpdatedBy should be at root");

        // Patch should succeed despite the polluting field
        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""replace"", ""path"": ""/diameter"", ""value"": 300}]"
        )!;

        await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);

        var readTwin = await Client.GetDigitalTwinAsync<BasicDigitalTwin>(digitalTwin.Id);
        Assert.NotNull(readTwin);
        Assert.Equal(300, ((JsonElement)readTwin.Contents["diameter"]).GetDouble());
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_RemoveProperty_DropsPerPropertyMetadata_AndUpdatesTwinLevelMetadata()
    {
        var trackedClient = new AgeDigitalTwinsClient(
            Client.GetDataSource(),
            new AgeDigitalTwinsClientOptions
            {
                GraphName = Client.GetGraphName(),
                ModelCacheExpiration = TimeSpan.Zero,
                TrackLastUpdatedBy = true,
            }
        );

        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        var digitalTwin = JsonNode.Parse(SampleData.TwinCrater)!.AsObject();
        string twinId = digitalTwin["$dtId"]!.GetValue<string>();
        await trackedClient.CreateOrReplaceDigitalTwinAsync<JsonObject>(
            twinId,
            digitalTwin,
            userId: "creator-user"
        );

        // A second property, so the test can prove unrelated metadata survives the delete.
        JsonPatch addDepth = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""add"", ""path"": ""/depth"", ""value"": 7}]"
        )!;
        await trackedClient.UpdateDigitalTwinAsync(twinId, addDepth, userId: "creator-user");

        var before = await trackedClient.GetDigitalTwinAsync<JsonObject>(twinId);
        var beforeMetadata = before!["$metadata"]!.AsObject();
        Assert.True(beforeMetadata.ContainsKey("diameter"));
        Assert.Equal(
            "creator-user",
            beforeMetadata["diameter"]!.AsObject()["lastUpdatedBy"]!.GetValue<string>()
        );
        DateTimeOffset beforeLastUpdateTime = DateTimeOffset.Parse(
            beforeMetadata["$lastUpdateTime"]!.GetValue<string>()
        );

        // Act - delete /diameter as a different user
        JsonPatch removeDiameter = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""remove"", ""path"": ""/diameter""}]"
        )!;
        await trackedClient.UpdateDigitalTwinAsync(
            twinId,
            removeDiameter,
            userId: "deleting-user"
        );

        // Assert
        var after = await trackedClient.GetDigitalTwinAsync<JsonObject>(twinId);
        Assert.NotNull(after);
        Assert.False(after!.ContainsKey("diameter"), "the removed property should be gone");

        var afterMetadata = after["$metadata"]!.AsObject();
        Assert.False(
            afterMetadata.ContainsKey("diameter"),
            "the orphaned $metadata.diameter entry must be dropped with the property"
        );
        Assert.Equal(
            "deleting-user",
            afterMetadata["$lastUpdatedBy"]!.GetValue<string>()
        );
        Assert.True(
            DateTimeOffset.Parse(afterMetadata["$lastUpdateTime"]!.GetValue<string>())
                >= beforeLastUpdateTime
        );

        // Unrelated property metadata is untouched
        Assert.True(afterMetadata.ContainsKey("depth"));
        Assert.Equal(
            "creator-user",
            afterMetadata["depth"]!.AsObject()["lastUpdatedBy"]!.GetValue<string>()
        );
    }

    [Fact]
    public async Task UpdateDigitalTwinAsync_RemoveThenReAddProperty_KeepsMetadata()
    {
        var trackedClient = new AgeDigitalTwinsClient(
            Client.GetDataSource(),
            new AgeDigitalTwinsClientOptions
            {
                GraphName = Client.GetGraphName(),
                ModelCacheExpiration = TimeSpan.Zero,
                TrackLastUpdatedBy = true,
            }
        );

        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        var digitalTwin = JsonNode.Parse(SampleData.TwinCrater)!.AsObject();
        string twinId = digitalTwin["$dtId"]!.GetValue<string>();
        await trackedClient.CreateOrReplaceDigitalTwinAsync<JsonObject>(
            twinId,
            digitalTwin,
            userId: "creator-user"
        );

        // Act - the same patch document removes and re-adds the property
        JsonPatch removeThenAdd = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""remove"", ""path"": ""/diameter""}, {""op"": ""add"", ""path"": ""/diameter"", ""value"": 42}]"
        )!;
        await trackedClient.UpdateDigitalTwinAsync(
            twinId,
            removeThenAdd,
            userId: "rewriting-user"
        );

        // Assert - the property still exists, so its metadata must too
        var after = await trackedClient.GetDigitalTwinAsync<JsonObject>(twinId);
        Assert.NotNull(after);
        Assert.True(after!.ContainsKey("diameter"));
        var afterMetadata = after["$metadata"]!.AsObject();
        Assert.True(
            afterMetadata.ContainsKey("diameter"),
            "$metadata.diameter must not be dropped when the property is re-added by the same patch"
        );
        Assert.Equal(
            "rewriting-user",
            afterMetadata["diameter"]!.AsObject()["lastUpdatedBy"]!.GetValue<string>()
        );
    }

    [Fact]
    public async Task Benchmark_UpdateDigitalTwinAsync()
    {
        // Load required models
        string[] models = [SampleData.DtdlCrater];
        await Client.CreateModelsAsync(models);

        // Create digital twin
        var digitalTwin = JsonSerializer.Deserialize<BasicDigitalTwin>(SampleData.TwinCrater);
        var createdTwin = await Client.CreateOrReplaceDigitalTwinAsync(
            digitalTwin!.Id,
            digitalTwin
        );

        JsonPatch jsonPatch = JsonSerializer.Deserialize<JsonPatch>(
            @"[{""op"": ""replace"", ""path"": ""/diameter"", ""value"": 123.45}]"
        )!;

        var stopwatch = new System.Diagnostics.Stopwatch();
        int iterations = 20;
        long totalMs = 0;

        for (int i = 0; i < iterations; i++)
        {
            stopwatch.Restart();
            await Client.UpdateDigitalTwinAsync(digitalTwin!.Id, jsonPatch);
            stopwatch.Stop();
            totalMs += stopwatch.ElapsedMilliseconds;
        }

        var avgMs = totalMs / (double)iterations;
        _output.WriteLine(
            $"Average UpdateDigitalTwinAsync time: {avgMs} ms over {iterations} runs"
        );
    }
}
