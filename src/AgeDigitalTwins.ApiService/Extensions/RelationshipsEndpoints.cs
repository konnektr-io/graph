using System.Text.Json;
using AgeDigitalTwins.ApiService.Helpers;
using AgeDigitalTwins.ApiService.Models;
using AgeDigitalTwins.Models;
using AgeDigitalTwins.ServiceDefaults.Authorization;
using AgeDigitalTwins.ServiceDefaults.Authorization.Models;
using Json.Patch;
using Microsoft.AspNetCore.Mvc;

namespace AgeDigitalTwins.ApiService.Extensions;

public static class RelationshipsEndpoints
{
    public static WebApplication MapRelationshipsEndpoints(this WebApplication app)
    {
        // Group for relationship endpoints
        var relationshipsGroup = app.MapGroup("/digitaltwins").WithTags("Relationships");

        // GET Incoming Relationships - Light read operation
        relationshipsGroup
            .MapGet(
                "/{id}/incomingrelationships",
                async (
                    string id,
                    HttpContext httpContext,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    string? relationshipName = httpContext.Request.Query["relationshipName"];

                    var (maxItemsPerPage, continuationToken) = RequestHelper.ParsePagination(
                        httpContext
                    );

                    var page = await client
                        .GetIncomingRelationshipsAsync<BasicRelationship>(id, cancellationToken)
                        .AsPages(continuationToken, maxItemsPerPage, cancellationToken)
                        .FirstAsync(cancellationToken);

                    // Strip $metadata from relationship responses for ADT compatibility
                    foreach (var item in page.Value)
                    {
                        if (item != null)
                        {
                            item.Metadata = null;
                            item.Properties.Remove(DigitalTwinsJsonPropertyNames.DigitalTwinMetadata);
                        }
                    }

                    return Results.Json(
                        new PageWithNextLink<BasicRelationship?>(page, httpContext.Request)
                    );
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Read)
            .RequireRateLimiting("LightOperations")
            .WithName("ListIncomingRelationships")
            .WithSummary("Lists all incoming relationships for a digital twin.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        // GET Relationships - Light read operation
        relationshipsGroup
            .MapGet(
                "/{id}/relationships",
                async (
                    string id,
                    HttpContext httpContext,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    string? relationshipName = httpContext.Request.Query["relationshipName"];

                    var (maxItemsPerPage, continuationToken) = RequestHelper.ParsePagination(
                        httpContext
                    );

                    var page = await client
                        .GetRelationshipsAsync<BasicRelationship>(
                            id,
                            relationshipName,
                            cancellationToken
                        )
                        .AsPages(continuationToken, maxItemsPerPage, cancellationToken)
                        .FirstAsync(cancellationToken);

                    // Strip $metadata from relationship responses for ADT compatibility
                    foreach (var item in page.Value)
                    {
                        if (item != null)
                        {
                            item.Metadata = null;
                            item.Properties.Remove(DigitalTwinsJsonPropertyNames.DigitalTwinMetadata);
                        }
                    }

                    return Results.Json(
                        new PageWithNextLink<BasicRelationship?>(page, httpContext.Request)
                    );
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Read)
            .RequireRateLimiting("LightOperations")
            .WithName("ListRelationships")
            .WithSummary("Lists all relationships for a digital twin.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        // GET Single Relationship - Light read operation
        relationshipsGroup
            .MapGet(
                "/{id}/relationships/{relationshipId}",
                (
                    string id,
                    string relationshipId,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    return client.GetRelationshipAsync<BasicRelationship>(
                        id,
                        relationshipId,
                        cancellationToken
                    );
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Read)
            .RequireRateLimiting("LightOperations")
            .WithName("GetRelationship")
            .WithSummary("Retrieves a specific relationship by its ID.")
            .Produces<BasicRelationship>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT Relationship - Heavy create/replace operation
        relationshipsGroup
            .MapPut(
                "/{id}/relationships/{relationshipId}",
                (
                    string id,
                    string relationshipId,
                    BasicRelationship relationship,
                    HttpContext httpContext,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    string? etag = RequestHelper.ParseETag(httpContext, "If-None-Match");
                    string? userId = RequestHelper.ParseUserId(httpContext);
                    if (string.IsNullOrEmpty(relationship.SourceId))
                    {
                        relationship.SourceId = id;
                    }
                    if (string.IsNullOrEmpty(relationship.Id))
                    {
                        relationship.Id = relationshipId;
                    }
                    return client.CreateOrReplaceRelationshipAsync(
                        id,
                        relationshipId,
                        relationship,
                        etag,
                        userId,
                        cancellationToken
                    );
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Write)
            .RequireRateLimiting("HeavyOperations")
            .WithName("CreateOrReplaceRelationship")
            .WithSummary("Creates or replaces a relationship for a digital twin.")
            .Produces<BasicRelationship>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        // PATCH Relationship - Heavy update operation
        relationshipsGroup
            .MapPatch(
                "/{id}/relationships/{relationshipId}",
                async (
                    string id,
                    string relationshipId,
                    JsonPatch patch,
                    HttpContext httpContext,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    string? etag = RequestHelper.ParseETag(httpContext, "If-Match");
                    string? userId = RequestHelper.ParseUserId(httpContext);
                    await client.UpdateRelationshipAsync(
                        id,
                        relationshipId,
                        patch,
                        etag,
                        userId,
                        cancellationToken
                    );
                    return Results.NoContent();
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Write)
            .RequireRateLimiting("HeavyOperations")
            .WithName("UpdateRelationship")
            .WithSummary("Updates a specific relationship for a digital twin.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        // DELETE Relationship - Heavy delete operation
        relationshipsGroup
            .MapDelete(
                "/{id}/relationships/{relationshipId}",
                async (
                    string id,
                    string relationshipId,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    await client.DeleteRelationshipAsync(id, relationshipId, cancellationToken);
                    return Results.NoContent();
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Delete)
            .RequireRateLimiting("HeavyOperations")
            .WithName("DeleteRelationship")
            .WithSummary("Deletes a specific relationship for a digital twin.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /relationships - Batch create/replace relationships
        var batchRelationshipsGroup = app.MapGroup("/relationships").WithTags("Relationships");

        batchRelationshipsGroup
            .MapPost(
                "/",
                async (
                    [FromBody] IEnumerable<BasicRelationship> relationships,
                    [FromServices] AgeDigitalTwinsClient client,
                    CancellationToken cancellationToken
                ) =>
                {
                    var result = await client.CreateOrReplaceRelationshipsAsync(
                        relationships,
                        cancellationToken
                    );
                    return Results.Ok(result);
                }
            )
            .RequirePermission(ResourceType.Relationships, PermissionAction.Write)
            .RequireRateLimiting("HeavyOperations")
            .WithName("CreateOrReplaceRelationshipsBatch")
            .WithSummary(
                "Creates or replaces relationships in a batch operation. Payloads larger than "
                + "100 items are split internally into chunks; batches above the configurable "
                + "ceiling (Parameters:MaxBatchSize, default 2000) are rejected with a 400. "
                + "Larger imports must use an import job."
            )
            .Produces<BatchRelationshipResult>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return app;
    }
}
