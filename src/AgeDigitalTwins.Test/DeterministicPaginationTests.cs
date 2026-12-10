using System.Text.Json;

namespace AgeDigitalTwins.Test;

/// <summary>
/// Integration coverage for deterministic offset pagination (issue #133).
///
/// Paged <c>SELECT * FROM relationships</c> used to return different relationship sets on
/// repeated runs against an unchanged graph: the pagination rewrite appended
/// <c>SKIP/LIMIT</c> to an unordered scan, and AGE is free to plan each page differently,
/// so pages overlapped and skipped rows while the total count stayed correct by construction.
///
/// These tests run through the real product path (<c>QueryAsync</c> + <c>AsPages</c>) the way
/// the API service pages, with a page size small enough to force many page turns. Each run
/// must return every seeded row exactly once, and two consecutive full paged runs must be
/// identical sequences.
/// </summary>
[Trait("Category", "Integration")]
public class DeterministicPaginationTests : TestBase
{
    private const int TwinCount = 12;
    private const int PageSize = 5;

    internal async Task IntializeAsync()
    {
        try
        {
            await Client.CreateModelsAsync([SampleData.DtdlRoom, SampleData.DtdlTemperatureSensor]);
        }
        catch { }
    }

    /// <summary>Seed twins and a ring of relationships (twin1 → twin2 → … → twin12 → twin1).</summary>
    private async Task SeedGraphAsync()
    {
        await IntializeAsync();

        for (int i = 1; i <= TwinCount; i++)
        {
            var twin =
                $$"""{"$dtId": "twin{{i}}", "$metadata": {"$model": "dtmi:com:adt:dtsample:room;1"}, "name": "Twin {{i}}"}""";
            await Client.CreateOrReplaceDigitalTwinAsync($"twin{i}", twin);
        }

        for (int i = 1; i <= TwinCount; i++)
        {
            int target = i % TwinCount + 1;
            var relationship =
                $$"""{"$relationshipId": "rel{{i}}", "$sourceId": "twin{{i}}", "$relationshipName": "rel_has_sensors", "$targetId": "twin{{target}}"}""";
            await Client.CreateOrReplaceRelationshipAsync($"twin{i}", $"rel{i}", relationship);
        }
    }

    private static string RelationshipKey(JsonDocument doc)
    {
        var root = doc.RootElement;
        // RETURN * over an edge flattens to the relationship properties.
        var rel = root.TryGetProperty("$relationshipId", out var id)
            ? root
            : root.GetProperty("R");
        return string.Join(
            "|",
            rel.GetProperty("$sourceId").GetString(),
            rel.GetProperty("$targetId").GetString(),
            rel.GetProperty("$relationshipName").GetString(),
            rel.GetProperty("$relationshipId").GetString()
        );
    }

    private async Task<List<string>> RunPagedRelationshipsAsync()
    {
        var keys = new List<string>();
        await foreach (var page in Client.QueryAsync<JsonDocument>("SELECT * FROM relationships").AsPages(pageSizeHint: PageSize))
        {
            if (page.Value is null)
            {
                continue;
            }
            keys.AddRange(page.Value.Select(d => RelationshipKey(d!)));
        }
        return keys;
    }

    [Fact]
    public async Task QueryAsync_PagedRelationships_ReturnsEachRowExactlyOnce_TwiceIdentically()
    {
        await SeedGraphAsync();

        var run1 = await RunPagedRelationshipsAsync();
        var run2 = await RunPagedRelationshipsAsync();

        Assert.Equal(TwinCount, run1.Count);
        Assert.Equal(TwinCount, run1.Distinct().Count());
        Assert.Equal(run1, run2);
    }

    [Fact]
    public async Task QueryAsync_PagedDigitalTwins_ReturnsEachRowExactlyOnce_TwiceIdentically()
    {
        await SeedGraphAsync();

        async Task<List<string>> RunAsync()
        {
            var ids = new List<string>();
            await foreach (var page in Client.QueryAsync<JsonDocument>("SELECT * FROM digitaltwins").AsPages(pageSizeHint: PageSize))
            {
                if (page.Value is null)
                {
                    continue;
                }
                ids.AddRange(page.Value.Select(d => d!.RootElement.GetProperty("$dtId").GetString()!));
            }
            return ids;
        }

        var run1 = await RunAsync();
        var run2 = await RunAsync();

        Assert.Equal(TwinCount, run1.Count);
        Assert.Equal(TwinCount, run1.Distinct().Count());
        Assert.Equal(run1, run2);
    }

    [Fact]
    public async Task QueryAsync_PagedCypherRelationships_ReturnsEachRowExactlyOnce_TwiceIdentically()
    {
        await SeedGraphAsync();

        async Task<List<string>> RunAsync()
        {
            var keys = new List<string>();
            await foreach (var page in Client.QueryAsync<JsonDocument>("MATCH (:Twin)-[r]->(:Twin) RETURN r").AsPages(pageSizeHint: PageSize))
            {
                if (page.Value is null)
                {
                    continue;
                }
                keys.AddRange(
                    page.Value.Select(d =>
                    {
                        var rel = d!.RootElement.GetProperty("r");
                        return string.Join(
                            "|",
                            rel.GetProperty("$sourceId").GetString(),
                            rel.GetProperty("$targetId").GetString(),
                            rel.GetProperty("$relationshipName").GetString(),
                            rel.GetProperty("$relationshipId").GetString()
                        );
                    })
                );
            }
            return keys;
        }

        var run1 = await RunAsync();
        var run2 = await RunAsync();

        Assert.Equal(TwinCount, run1.Count);
        Assert.Equal(TwinCount, run1.Distinct().Count());
        Assert.Equal(run1, run2);
    }

    [Fact]
    public async Task QueryAsync_PagedCountQuery_StillReturnsSingleAggregateRow()
    {
        await SeedGraphAsync();

        var counts = new List<int>();
        await foreach (var page in Client.QueryAsync<JsonDocument>("SELECT COUNT() FROM digitaltwins").AsPages(pageSizeHint: PageSize))
        {
            if (page.Value is null)
            {
                continue;
            }
            // COUNT() deserialises as a property map ({"COUNT": n}) or a bare number
            // depending on the column shape — accept both, this test is about the row count.
            counts.AddRange(
                page.Value.Select(d =>
                {
                    var root = d!.RootElement;
                    return root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("COUNT", out var count)
                            ? count.GetInt32()
                            : root.GetInt32();
                })
            );
        }

        Assert.Single(counts);
        Assert.Equal(TwinCount, counts[0]);
    }
}
