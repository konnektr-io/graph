using System;
using System.Net;

namespace AgeDigitalTwins.Exceptions;

/// <summary>
/// Base type for all SDK errors that map to an HTTP status.
/// The REST API's global exception handler writes <see cref="StatusCode"/> as the
/// response status and the exception type name as the ProblemDetails <c>type</c>.
/// See the "Errors &amp; Failure Modes" docs page for the full HTTP mapping table.
/// </summary>
public class AgeDigitalTwinsException(string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.InternalServerError;
}

/// <summary>
/// HTTP 412 <c>Precondition Failed</c> (Azure ADT SDK: <c>ConditionNotMet</c>).
/// Thrown when an <c>If-Match</c> ETag does not equal the entity's current
/// <c>$etag</c> (PATCH twin / relationship / component), or when
/// <c>If-None-Match: *</c> is sent for an entity that already exists
/// (PUT twin / relationship). Every write regenerates <c>$etag</c>, so this
/// normally means a concurrent writer changed the entity since it was read —
/// re-read, retry with the fresh ETag, or omit <c>If-Match</c> for last-write-wins.
/// </summary>
public class PreconditionFailedException : AgeDigitalTwinsException
{
    public PreconditionFailedException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.PreconditionFailed;
    }
}

/// <summary>HTTP 409. A model with the same DTMI already exists; model creation is not an upsert.</summary>
public class ModelAlreadyExistsException : AgeDigitalTwinsException
{
    public ModelAlreadyExistsException()
        : base("The model provided already exists.")
    {
        StatusCode = HttpStatusCode.Conflict;
    }

    public ModelAlreadyExistsException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.Conflict;
    }
}

/// <summary>HTTP 404. The referenced model (DTMI) does not exist. Create it with <c>POST /models</c> first.</summary>
public class ModelNotFoundException : AgeDigitalTwinsException
{
    public ModelNotFoundException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.NotFound;
    }
}

/// <summary>HTTP 409. The model cannot be deleted because other models still reference it (inheritance/components). Delete dependents first.</summary>
public class ModelReferencesNotDeletedException : AgeDigitalTwinsException
{
    public ModelReferencesNotDeletedException()
        : base("The model refers to models that are not deleted.")
    {
        StatusCode = HttpStatusCode.Conflict;
    }
}

/// <summary>HTTP 400. The supplied DTDL models could not be parsed (malformed DTMI, unresolved reference, invalid DTDL).</summary>
public class DTDLParserParsingException : AgeDigitalTwinsException
{
    public DTDLParserParsingException(DTDLParser.ParsingException exception)
        : base($"The models provided could not be parsed:\n{exception}")
    {
        StatusCode = HttpStatusCode.BadRequest;
    }
}

/// <summary>HTTP 400. The requested feature or operation is not supported by this build.</summary>
public class NotSupportedException : AgeDigitalTwinsException
{
    public NotSupportedException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.BadRequest;
    }
}

/// <summary>HTTP 404. No digital twin with the given id exists.</summary>
public class DigitalTwinNotFoundException : AgeDigitalTwinsException
{
    public DigitalTwinNotFoundException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.NotFound;
    }
}

/// <summary>HTTP 404. The relationship target twin does not exist. Create the target before the relationship.</summary>
public class TargetTwinNotFoundException : AgeDigitalTwinsException
{
    public TargetTwinNotFoundException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.NotFound;
    }
}

/// <summary>HTTP 404. No relationship with the given id exists on the given source twin.</summary>
public class RelationshipNotFoundException : AgeDigitalTwinsException
{
    public RelationshipNotFoundException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.NotFound;
    }
}

/// <summary>HTTP 404. The named component does not exist on the twin (or is not declared in its model).</summary>
public class ComponentNotFoundException : AgeDigitalTwinsException
{
    public ComponentNotFoundException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.NotFound;
    }
}

/// <summary>HTTP 400. Payload failed DTDL/property validation, or a JSON Patch could not be applied.</summary>
public class ValidationFailedException : AgeDigitalTwinsException
{
    public ValidationFailedException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.BadRequest;
    }
}

/// <summary>HTTP 503. pgvector is not available in this database; vector search/index operations are disabled (the rest of the API is unaffected).</summary>
public class PgVectorNotAvailableException : AgeDigitalTwinsException
{
    public PgVectorNotAvailableException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.ServiceUnavailable;
    }
}

/// <summary>HTTP 400. The ADT query could not be parsed or executed (bad Cypher / unknown function).</summary>
public class InvalidAdtQueryException : AgeDigitalTwinsException
{
    public InvalidAdtQueryException(string message)
        : base(message)
    {
        StatusCode = HttpStatusCode.BadRequest;
    }
}

/// <summary>HTTP 400. Batch exceeds the configured maximum (<c>Parameters:MaxBatchSize</c>, default 2000). Split the payload or use an import job.</summary>
public class DigitalTwinBatchLimitExceededException : AgeDigitalTwinsException
{
    public int Limit { get; }

    public DigitalTwinBatchLimitExceededException(int batchSize, int limit)
        : base(
            $"Batch size ({batchSize}) exceeds maximum allowed size ({limit}). "
            + "Split the payload into smaller batches or use an import job for large imports."
        )
    {
        Limit = limit;
        StatusCode = HttpStatusCode.BadRequest;
    }
}

/// <summary>
/// SDK-internal signal (not an HTTP response): the database connection was lost
/// mid-operation. Import jobs treat this as resumable — the job stays
/// <c>Running</c> with its checkpoint and is resumed later instead of failing.
/// </summary>
public class DatabaseConnectivityException : Exception
{
    public DatabaseConnectivityException(string message)
        : base(message) { }

    public DatabaseConnectivityException(string message, Exception innerException)
        : base(message, innerException) { }
}
