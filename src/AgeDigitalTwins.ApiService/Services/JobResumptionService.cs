using AgeDigitalTwins.Models;

namespace AgeDigitalTwins.ApiService.Services;

/// <summary>
/// Background service that continuously monitors and resumes incomplete jobs.
/// Checks for jobs to resume every 2 minutes.
/// </summary>
public class JobResumptionService(
    AgeDigitalTwinsClient client,
    IBlobStorageService blobStorageService,
    ILogger<JobResumptionService> logger
) : BackgroundService
{
    private readonly AgeDigitalTwinsClient _client =
        client ?? throw new ArgumentNullException(nameof(client));
    private readonly IBlobStorageService _blobStorageService =
        blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
    private readonly ILogger<JobResumptionService> _logger =
        logger ?? throw new ArgumentNullException(nameof(logger));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Starting job resumption service - will check for jobs to resume every 2 minutes"
        );

        // Wait a bit to ensure the application is fully started
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _logger.LogDebug("Checking for jobs to resume...");

                // Find jobs that need to be resumed
                var jobsToResume = await _client.GetJobsToResumeAsync(stoppingToken);

                if (jobsToResume.Count == 0)
                {
                    _logger.LogDebug("No incomplete jobs found to resume");
                }
                else
                {
                    _logger.LogInformation(
                        "Found {JobCount} incomplete jobs to resume",
                        jobsToResume.Count
                    );

                    // Resume each job
                    foreach (var job in jobsToResume)
                    {
                        try
                        {
                            _logger.LogInformation(
                                "Attempting to resume job {JobId} of type {JobType} (status: {Status})",
                                job.Id,
                                job.JobType,
                                job.Status
                            );

                            // Skip if not an import job
                            if (job.JobType != "import")
                            {
                                _logger.LogWarning(
                                    "Job {JobId} is not an import job (type: {JobType}), skipping resumption",
                                    job.Id,
                                    job.JobType
                                );
                                continue;
                            }

                            // Get blob URIs from job request data
                            var inputBlobUri = job.InputBlobUri;
                            var outputBlobUri = job.OutputBlobUri;

                            if (
                                string.IsNullOrEmpty(inputBlobUri)
                                || string.IsNullOrEmpty(outputBlobUri)
                            )
                            {
                                _logger.LogWarning(
                                    "Job {JobId} is missing blob URIs (input: {InputUri}, output: {OutputUri}), skipping resumption",
                                    job.Id,
                                    inputBlobUri,
                                    outputBlobUri
                                );
                                continue;
                            }

                            // Skip jobs this replica is already executing. The lease is
                            // process-wide and covers a whole process, so an expired
                            // lease alone would otherwise let this service "take over"
                            // a job the same replica is still running (#137).
                            if (_client.IsJobExecutingLocally(job.Id))
                            {
                                _logger.LogDebug(
                                    "Job {JobId} is already executing on this instance, skipping",
                                    job.Id
                                );
                                continue;
                            }

                            // Try to acquire lock for this job first
                            var lockAcquired = await _client.JobService.TryAcquireJobLockAsync(
                                job.Id,
                                cancellationToken: stoppingToken
                            );
                            if (!lockAcquired)
                            {
                                _logger.LogDebug(
                                    "Could not acquire lock for job {JobId}, skipping (likely being processed by another instance)",
                                    job.Id
                                );
                                continue;
                            }

                            try
                            {
                                // Get blob streams
                                await using var inputStream =
                                    await _blobStorageService.GetReadStreamAsync(
                                        new Uri(inputBlobUri)
                                    );
                                // For job resumption, use append mode to continue writing where we left off
                                await using var outputStream =
                                    await _blobStorageService.GetWriteStreamAsync(
                                        new Uri(outputBlobUri),
                                        appendMode: true
                                    );

                                // Resume the job execution
                                var result = await _client.ResumeImportJobAsync(
                                    job.Id,
                                    inputStream,
                                    outputStream,
                                    stoppingToken
                                );

                                // The resumed run records its own final status; the
                                // service owns the lock it pre-acquired, so hand it back
                                // with a stated reason instead of leaving it to expire.
                                await _client.JobService.ReleaseJobLockAsync(
                                    job.Id,
                                    CancellationToken.None,
                                    reason: $"resumed run finished with status {result.Status}"
                                );

                                _logger.LogInformation(
                                    "Successfully resumed job {JobId} with status {Status}",
                                    job.Id,
                                    result.Status
                                );
                            }
                            catch (AgeDigitalTwins.Exceptions.JobAlreadyRunningException)
                            {
                                // Another caller in this process started the job between
                                // the check above and the lock acquisition. Not a fault:
                                // leave it alone (and keep the lock, the owner uses it).
                                _logger.LogInformation(
                                    "Job {JobId} started executing on this instance while resumption was being prepared; skipping",
                                    job.Id
                                );
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(
                                    ex,
                                    "Failed to resume job {JobId}: {Error}",
                                    job.Id,
                                    ex.Message
                                );

                                // Only overwrite a status the run did not get to write.
                                // A run that already recorded Succeeded/PartiallySucceeded
                                // (or Failed itself) must not be relabelled here: that is
                                // how #137 ended with a row reading `failed` while the run
                                // went on to succeed.
                                JobStatus? currentStatus = null;
                                try
                                {
                                    currentStatus = (
                                        await _client.GetImportJobAsync(job.Id)
                                    )?.Status;
                                }
                                catch (Exception readEx)
                                {
                                    _logger.LogWarning(
                                        readEx,
                                        "Could not re-read job {JobId} before marking it failed",
                                        job.Id
                                    );
                                }

                                if (
                                    currentStatus == JobStatus.Running
                                    || currentStatus == JobStatus.Notstarted
                                    || currentStatus == null
                                )
                                {
                                    try
                                    {
                                        await _client.JobService.UpdateJobStatusAsync(
                                            job.Id,
                                            JobStatus.Failed,
                                            errorData: new JobError
                                            {
                                                Code = ex.GetType().Name,
                                                Message = "Job could not be resumed",
                                                Details = new Dictionary<string, object>
                                                {
                                                    { "message", ex.Message },
                                                    {
                                                        "stackTrace",
                                                        ex.StackTrace ?? string.Empty
                                                    },
                                                    {
                                                        "timestamp",
                                                        DateTime.UtcNow.ToString("o")
                                                    },
                                                    { "fatal", true },
                                                },
                                            },
                                            cancellationToken: stoppingToken
                                        );
                                    }
                                    catch (Exception updateEx)
                                    {
                                        _logger.LogWarning(
                                            updateEx,
                                            "Failed to update status to Failed for job {JobId}: {Error}",
                                            job.Id,
                                            updateEx.Message
                                        );
                                    }
                                }
                                else
                                {
                                    _logger.LogInformation(
                                        "Job {JobId} already recorded status {Status}; not overwriting it with Failed",
                                        job.Id,
                                        currentStatus
                                    );
                                }

                                // Release the lock since we failed to process the job
                                try
                                {
                                    await _client.JobService.ReleaseJobLockAsync(
                                        job.Id,
                                        CancellationToken.None,
                                        reason: $"resume aborted: {ex.GetType().Name}"
                                    );
                                }
                                catch (Exception lockEx)
                                {
                                    _logger.LogWarning(
                                        lockEx,
                                        "Failed to release lock for job {JobId}: {Error}",
                                        job.Id,
                                        lockEx.Message
                                    );
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(
                                ex,
                                "Failed to resume job {JobId}: {Error}",
                                job.Id,
                                ex.Message
                            );
                        }
                    }
                }

                // Periodically purge expired jobs (every hour - check if we're at minute 0)
                if (DateTime.UtcNow.Minute == 0)
                {
                    try
                    {
                        _logger.LogDebug("Purging expired jobs...");
                        var purgedCount = await _client.JobService.PurgeExpiredJobsAsync(
                            stoppingToken
                        );
                        if (purgedCount > 0)
                        {
                            _logger.LogInformation(
                                "Purged {PurgedCount} expired jobs",
                                purgedCount
                            );
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error during job purging");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during job resumption service execution");
            }

            // Wait 2 minutes before the next check
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Expected when the service is stopping
                break;
            }
        }

        _logger.LogInformation("Job resumption service stopped");
    }
}
