using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using AgeDigitalTwins.Storage;

namespace AgeDigitalTwins.ApiService.Services;

/// <summary>
/// Azure Blob Storage implementation of blob storage service.
/// Supports Azure Storage with managed identity authentication.
/// </summary>
public class AzureBlobStorageService(ILogger<AzureBlobStorageService> logger) : IBlobStorageService
{
    private readonly ILogger<AzureBlobStorageService> _logger =
        logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task<Stream> GetReadStreamAsync(Uri blobUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobUri.AbsoluteUri);

        try
        {
            _logger.LogDebug("Getting read stream for blob URI: {BlobUri}", blobUri);

            var blobClient = CreateBlobClient(blobUri);

            // Check if blob exists
            var response = await blobClient.ExistsAsync();
            if (!response.Value)
            {
                throw new FileNotFoundException($"Blob not found: {blobUri}");
            }

            // Use OpenReadAsync to get a stream that directly reads from blob storage
            var readStream = await blobClient.OpenReadAsync();

            _logger.LogInformation("Successfully opened read stream for blob: {BlobUri}", blobUri);
            return readStream;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get read stream for blob URI: {BlobUri}", blobUri);
            throw;
        }
    }

    public async Task<Stream> GetWriteStreamAsync(Uri blobUri)
    {
        // Default behavior is to overwrite for backward compatibility
        return await GetWriteStreamAsync(blobUri, appendMode: false);
    }

    public async Task<Stream> GetWriteStreamAsync(Uri blobUri, bool appendMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobUri.AbsoluteUri);

        try
        {
            _logger.LogDebug(
                "Getting write stream for blob URI: {BlobUri} (append mode: {AppendMode})",
                blobUri,
                appendMode
            );

            // Always use AppendBlobClient for consistency - blob type cannot be changed once created
            var appendBlobClient = CreateAppendBlobClient(blobUri);
            var createOptions = new AppendBlobCreateOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/x-ndjson" },
            };

            // Check if blob exists
            var exists = await appendBlobClient.ExistsAsync();
            if (exists.Value)
            {
                // Check if it's already an append blob
                var properties = await appendBlobClient.GetPropertiesAsync();
                if (properties.Value.BlobType != Azure.Storage.Blobs.Models.BlobType.Append)
                {
                    _logger.LogWarning(
                        "Blob {BlobUri} exists but is not an AppendBlob (type: {BlobType}). "
                            + "Cannot use existing blob of different type.",
                        blobUri,
                        properties.Value.BlobType
                    );
                    throw new InvalidOperationException(
                        $"Cannot use existing blob of type {properties.Value.BlobType}. "
                            + "Blob must be an AppendBlob for this service."
                    );
                }

                if (appendMode)
                {
                    _logger.LogDebug("Existing AppendBlob found, will append to it");
                }
                else
                {
                    _logger.LogDebug("Existing AppendBlob found, will overwrite it");
                    // Create replaces the blob and truncates it to zero length.
                    await appendBlobClient.CreateAsync(createOptions);
                }
            }
            else
            {
                _logger.LogDebug("AppendBlob does not exist, creating new one");
                // Create the append blob with proper content type
                await appendBlobClient.CreateAsync(createOptions);
            }

            // Append blocks without a position/ETag precondition.
            //
            // AppendBlobClient.OpenWriteAsync(overwrite: false) captures the blob's
            // ETag at open and sends it as If-Match on every AppendBlock. Any block
            // appended by another writer after that point makes every later append
            // fail with 412 ConditionNotMet — which is exactly what happened to the
            // output log of a resumed import in #137. Appending through
            // BufferedAppendStream leaves the precondition out, so a fresh writer
            // cannot be poisoned by a stale one; the job lock, not the blob, decides
            // who is allowed to write.
            var maxBlockSize = appendBlobClient.AppendBlobMaxAppendBlockBytes;
            return new BufferedAppendStream(
                async (block, cancellationToken) =>
                {
                    using var content = new MemoryStream(block.ToArray(), writable: false);
                    await appendBlobClient.AppendBlockAsync(
                        content,
                        cancellationToken: cancellationToken
                    );
                },
                maxBlockSize
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to get write stream for blob URI: {BlobUri} (append mode: {AppendMode})",
                blobUri,
                appendMode
            );
            throw;
        }
    }

    private static bool HasSasToken(Uri blobUri)
    {
        // SAS tokens typically start with ?sv= and include at least sig, se, sp, etc.
        var query = blobUri.Query;
        return !string.IsNullOrWhiteSpace(query) && query.Contains("sv=") && query.Contains("sig=");
    }

    private BlobClient CreateBlobClient(Uri blobUri)
    {
        if (HasSasToken(blobUri))
        {
            _logger.LogDebug("Detected SAS token in blob URI, using anonymous access: {BlobUri}", blobUri);
            return new BlobClient(blobUri);
        }
        else
        {
            _logger.LogDebug("No SAS token detected, using managed identity: {BlobUri}", blobUri);
            var credential = new DefaultAzureCredential();
            return new BlobClient(blobUri, credential);
        }
    }

    private AppendBlobClient CreateAppendBlobClient(Uri blobUri)
    {
        if (HasSasToken(blobUri))
        {
            _logger.LogDebug("Detected SAS token in blob URI, using anonymous access: {BlobUri}", blobUri);
            return new AppendBlobClient(blobUri);
        }
        else
        {
            _logger.LogDebug("No SAS token detected, using managed identity: {BlobUri}", blobUri);
            var credential = new DefaultAzureCredential();
            return new AppendBlobClient(blobUri, credential);
        }
    }
}
