using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Models;
using Microsoft.Extensions.Logging;

namespace AgeDigitalTwins;

public partial class AgeDigitalTwinsClient
{
    /// <summary>
    /// Creates and executes an import job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="inputStream">The input stream containing ND-JSON data.</param>
    /// <param name="outputStream">The output stream for logging and progress.</param>
    /// <param name="options">Import job options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The import job result.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured or job ID already exists.</exception>
    /// <exception cref="ArgumentNullException">Thrown when input or output stream is null.</exception>
    /// <exception cref="ArgumentException">Thrown when the input stream contains invalid data.</exception>
    public async virtual Task<JobRecord> ImportGraphAsync(
        string jobId,
        Stream inputStream,
        Stream outputStream,
        ImportJobOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        return await ImportGraphAsync<object>(
            jobId,
            inputStream,
            outputStream,
            options,
            request: null,
            cancellationToken
        );
    }

    /// <summary>
    /// Creates and executes an import job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="inputStream">The input stream containing ND-JSON data.</param>
    /// <param name="outputStream">The output stream for logging and progress.</param>
    /// <param name="options">Import job options.</param>
    /// <param name="request">Original import job request to store in database.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The import job result.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured or job ID already exists.</exception>
    /// <exception cref="ArgumentNullException">Thrown when input or output stream is null.</exception>
    /// <exception cref="ArgumentException">Thrown when the input stream contains invalid data.</exception>
    public async virtual Task<JobRecord> ImportGraphAsync<TRequest>(
        string jobId,
        Stream inputStream,
        Stream outputStream,
        ImportJobOptions? options = null,
        TRequest? request = default,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            throw new ArgumentException("Job ID cannot be null or empty.", nameof(jobId));

        if (inputStream == null)
            throw new ArgumentNullException(nameof(inputStream));

        if (outputStream == null)
            throw new ArgumentNullException(nameof(outputStream));

        // Use the options if provided, otherwise create default options
        options ??= new ImportJobOptions();

        // Create a stream factory that returns the provided streams
        Func<CancellationToken, Task<(Stream inputStream, Stream outputStream)>> streamFactory = (
            ct
        ) => Task.FromResult((inputStream, outputStream));

        // Delegate to the factory-based method with synchronous execution and stream disposal based on options
        return await ImportGraphAsync(
            jobId,
            streamFactory,
            options,
            request,
            executeInBackground: false,
            cancellationToken
        );
    }

    /// <summary>
    /// Creates and executes an import job using stream factories for background execution.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="streamFactory">Factory function that creates input and output streams.</param>
    /// <param name="options">Import job options.</param>
    /// <param name="request">Original import job request to store in database.</param>
    /// <param name="executeInBackground">Whether to execute the job in background.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The import job result.</returns>
    public async virtual Task<JobRecord> ImportGraphAsync<TRequest>(
        string jobId,
        Func<CancellationToken, Task<(Stream inputStream, Stream outputStream)>> streamFactory,
        ImportJobOptions? options = null,
        TRequest? request = default,
        bool executeInBackground = false,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            throw new ArgumentException("Job ID cannot be null or empty.", nameof(jobId));

        if (streamFactory == null)
            throw new ArgumentNullException(nameof(streamFactory));

        // Use the options if provided, otherwise create default options
        options ??= new ImportJobOptions();

        // For background execution, always dispose streams
        // For synchronous execution, respect the LeaveOpen option
        bool shouldDisposeStreams = executeInBackground || !options.LeaveOpen;

        // Check if job already exists
        var existingJob = await JobService.GetJobAsync(jobId, cancellationToken);

        if (existingJob != null)
        {
            // Job already exists - throw exception
            throw new InvalidOperationException($"Job with ID '{jobId}' already exists.");
        }

        // Re-entrancy guard: a stale/expired lease must not let this process start a
        // second execution of a job it is still running (see JobExecutionRegistry).
        if (_jobExecutions.IsRunning(jobId))
        {
            throw new AgeDigitalTwins.Exceptions.JobAlreadyRunningException(jobId);
        }

        // Create new job record
        var jobRecord = await JobService.CreateJobAsync(
            jobId,
            "import",
            request,
            cancellationToken
        );

        // Try to acquire a distributed lock for the job
        var lockAcquired = await JobService.TryAcquireJobLockAsync(
            jobId,
            cancellationToken: cancellationToken
        );
        if (!lockAcquired)
        {
            throw new InvalidOperationException(
                $"Failed to acquire lock for job {jobId}. Job may already be running on another instance."
            );
        }

        if (!_jobExecutions.TryBegin(jobId))
        {
            // Lost a same-process race between the check above and the lock acquisition.
            await JobService.ReleaseJobLockAsync(
                jobId,
                CancellationToken.None,
                reason: "import not started: already executing on this instance"
            );
            throw new AgeDigitalTwins.Exceptions.JobAlreadyRunningException(jobId);
        }

        var backgroundStarted = false;

        try
        {
            // Check if there's an existing checkpoint for this job
            var checkpoint = await JobService.LoadCheckpointAsync(jobId, cancellationToken);

            if (executeInBackground)
            {
                // For background execution, the job stays Notstarted (the state it was
                // created in) until the background task actually begins processing.
                // This aligns with the ADT import-jobs API, where a job that has not
                // yet commenced is reported as "notstarted" rather than "running".
                // Blob-access failures (e.g. a 403 on the input blob) therefore
                // surface while the job is still Notstarted, and it transitions to
                // Failed without ever showing a misleading "running" status.

                // Update the job record to reflect the current (Notstarted) status
                jobRecord = await JobService.GetJobAsync(jobId, cancellationToken) ?? jobRecord;

                // Start the job execution in the background with proper stream lifecycle
                _ = Task.Run(
                    async () =>
                    {
                        try
                        {
                            // Create streams within the background task
                            var (inputStream, outputStream) = await streamFactory(
                                cancellationToken
                            );

                            await using (inputStream)
                            await using (outputStream)
                            {
                                // Streams opened successfully - only now is the job Running
                                await JobService.UpdateJobStatusAsync(
                                    jobId,
                                    JobStatus.Running,
                                    cancellationToken: cancellationToken
                                );

                                // Start job execution with checkpoint support
                                var result = await StreamingImportJob.ExecuteWithCheckpointAsync(
                                    this,
                                    inputStream,
                                    outputStream,
                                    jobId,
                                    checkpoint,
                                    options,
                                    cancellationToken
                                );

                                // Update job record with final result
                                await JobService.UpdateJobStatusAsync(
                                    jobId,
                                    result.Status,
                                    resultData: new
                                    {
                                        modelsCreated = result.ModelsCreated,
                                        twinsCreated = result.TwinsCreated,
                                        relationshipsCreated = result.RelationshipsCreated,
                                        errorCount = result.ErrorCount,
                                    },
                                    errorData: result.Error,
                                    cancellationToken: cancellationToken
                                );
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            // Job was cancelled - update status to Cancelled in database
                            await JobService.UpdateJobStatusAsync(
                                jobId,
                                JobStatus.Cancelled,
                                errorData: new JobError
                                {
                                    Code = "OperationCanceledException",
                                    Message = "Job was cancelled",
                                    Details = new Dictionary<string, object>
                                    {
                                        { "cancelled", true },
                                        { "timestamp", DateTime.UtcNow.ToString("o") },
                                    },
                                },
                                cancellationToken: CancellationToken.None // Use None since job is being cancelled
                            );
                        }
                        catch (Exception ex)
                        {
                            // If the job never started (still Notstarted), the exception came
                            // from opening the blob streams (e.g. a 403) - mark it Failed.
                            // It never reached Running, so there is no checkpoint to resume from.
                            var currentJob = await JobService.GetJobAsync(
                                jobId,
                                CancellationToken.None
                            );
                            if (currentJob?.Status == JobStatus.Notstarted)
                            {
                                await JobService.UpdateJobStatusAsync(
                                    jobId,
                                    JobStatus.Failed,
                                    errorData: new JobError
                                    {
                                        Code = ex.GetType().Name,
                                        Message = ex.Message,
                                        Details = new Dictionary<string, object>
                                        {
                                            { "stackTrace", ex.StackTrace ?? string.Empty },
                                            { "timestamp", DateTime.UtcNow.ToString("o") },
                                            { "failedBeforeStart", true },
                                            { "fatal", true },
                                        },
                                    },
                                    cancellationToken: CancellationToken.None
                                );
                            }
                            // Only mark job as failed for truly fatal exceptions
                            // Other exceptions should be handled by the job itself and result in proper status determination
                            else if (IsFatalException(ex))
                            {
                                await JobService.UpdateJobStatusAsync(
                                    jobId,
                                    JobStatus.Failed,
                                    errorData: new JobError
                                    {
                                        Code = ex.GetType().Name,
                                        Message = ex.Message,
                                        Details = new Dictionary<string, object>
                                        {
                                            { "stackTrace", ex.StackTrace ?? string.Empty },
                                            { "timestamp", DateTime.UtcNow.ToString("o") },
                                            { "fatal", true },
                                        },
                                    },
                                    cancellationToken: cancellationToken
                                );
                            }
                            else
                            {
                                // For non-fatal exceptions, let the job result determine the final status
                                // This includes processing errors that should result in PartiallySucceeded
                                // The job itself will have already determined the appropriate status
                            }
                        }
                        finally
                        {
                            // Always release the lock when done — with a stated reason,
                            // so a release never looks like an unexplained loss (#137).
                            _jobExecutions.End(jobId);
                            await JobService.ReleaseJobLockAsync(
                                jobId,
                                CancellationToken.None,
                                reason: "background import execution finished"
                            );
                        }
                    },
                    cancellationToken
                );

                // Return the job record immediately for background execution
                backgroundStarted = true;
                return jobRecord;
            }
            else
            {
                // For synchronous execution, create streams and proceed
                var (inputStream, outputStream) = await streamFactory(cancellationToken);

                if (shouldDisposeStreams)
                {
                    await using (inputStream)
                    await using (outputStream)
                    {
                        // Start job execution with checkpoint support
                        var result = await StreamingImportJob.ExecuteWithCheckpointAsync(
                            this,
                            inputStream,
                            outputStream,
                            jobId,
                            checkpoint,
                            options,
                            cancellationToken
                        );

                        // Update job record with final result
                        await JobService.UpdateJobStatusAsync(
                            jobId,
                            result.Status,
                            resultData: new
                            {
                                modelsCreated = result.ModelsCreated,
                                twinsCreated = result.TwinsCreated,
                                relationshipsCreated = result.RelationshipsCreated,
                                errorCount = result.ErrorCount,
                            },
                            errorData: result.Error,
                            cancellationToken: cancellationToken
                        );

                        // Get the updated job record
                        var updatedJob = await JobService.GetJobAsync(jobId, cancellationToken);
                        return updatedJob ?? jobRecord;
                    }
                }
                else
                {
                    // Don't dispose streams - they're owned by the caller
                    var result = await StreamingImportJob.ExecuteWithCheckpointAsync(
                        this,
                        inputStream,
                        outputStream,
                        jobId,
                        checkpoint,
                        options,
                        cancellationToken
                    );

                    // Update job record with final result
                    await JobService.UpdateJobStatusAsync(
                        jobId,
                        result.Status,
                        resultData: new
                        {
                            modelsCreated = result.ModelsCreated,
                            twinsCreated = result.TwinsCreated,
                            relationshipsCreated = result.RelationshipsCreated,
                            errorCount = result.ErrorCount,
                        },
                        errorData: result.Error,
                        cancellationToken: cancellationToken
                    );

                    // Get the updated job record
                    var updatedJob = await JobService.GetJobAsync(jobId, cancellationToken);
                    return updatedJob ?? jobRecord;
                }
            }
        }
        catch (Exception ex)
        {
            // Update job status to failed if an exception occurs
            await JobService.UpdateJobStatusAsync(
                jobId,
                JobStatus.Failed,
                errorData: new JobError
                {
                    Code = ex.GetType().Name,
                    Message = ex.Message,
                    Details = new Dictionary<string, object>
                    {
                        { "stackTrace", ex.StackTrace ?? string.Empty },
                        { "timestamp", DateTime.UtcNow.ToString("o") },
                    },
                },
                cancellationToken: cancellationToken
            );

            if (executeInBackground)
            {
                // For background execution, return the job record with failed status
                return jobRecord;
            }
            else
            {
                // For synchronous execution, re-throw the exception
                throw;
            }
        }
        finally
        {
            // Only release the lock for synchronous execution
            // For background execution, the lock is released in the background task
            if (!executeInBackground)
            {
                _jobExecutions.End(jobId);
                await JobService.ReleaseJobLockAsync(
                    jobId,
                    cancellationToken,
                    reason: "synchronous import execution finished"
                );
            }
            else if (!backgroundStarted)
            {
                // The background task never ran (e.g. loading its checkpoint threw), so
                // nothing else will hand the lock back. Do it here, with the reason.
                _jobExecutions.End(jobId);
                await JobService.ReleaseJobLockAsync(
                    jobId,
                    CancellationToken.None,
                    reason: "background import failed before it started"
                );
            }
        }
    }

    /// <summary>
    /// Gets an import job by ID.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>The job record if found; otherwise null.</returns>
    public async virtual Task<JobRecord?> GetImportJobAsync(string jobId)
    {
        return await JobService.GetJobAsync(jobId);
    }

    /// <summary>
    /// Gets an import job by ID (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>The job record if found; otherwise null.</returns>
    public virtual JobRecord? GetImportJob(string jobId)
    {
        return GetImportJobAsync(jobId).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Lists all import jobs.
    /// </summary>
    /// <returns>A collection of all import jobs.</returns>
    public async virtual Task<IEnumerable<JobRecord>> GetImportJobsAsync()
    {
        return await JobService.ListJobsAsync("import");
    }

    /// <summary>
    /// Cancels an import job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and cancellation was requested; otherwise false.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured.</exception>
    public async virtual Task<bool> CancelImportJobAsync(string jobId)
    {
        try
        {
            // Set status to Cancelling to signal the running job to stop gracefully
            // The job itself will set the status to Cancelled when it actually stops
            return await JobService.UpdateJobStatusAsync(jobId, JobStatus.Cancelling);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Cancels an import job (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and cancellation was requested; otherwise false.</returns>
    public virtual bool CancelImportJob(string jobId)
    {
        return CancelImportJobAsync(jobId).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Deletes an import job from the job store.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and deleted; otherwise false.</returns>
    public async virtual Task<bool> DeleteImportJobAsync(string jobId)
    {
        try
        {
            await JobService.DeleteJobAsync(jobId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes an import job from the job store (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and deleted; otherwise false.</returns>
    public virtual bool DeleteImportJob(string jobId)
    {
        return DeleteImportJobAsync(jobId).GetAwaiter().GetResult();
    }

    // Delete Job Methods

    /// <summary>
    /// Creates and executes a delete job that removes all relationships, twins, and models.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The delete job result.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured or job ID already exists.</exception>
    /// <exception cref="ArgumentException">Thrown when job ID is null or empty.</exception>
    public async virtual Task<JobRecord> DeleteAllAsync(
        string jobId,
        CancellationToken cancellationToken = default
    )
    {
        return await DeleteAllAsync(jobId, options: null, cancellationToken);
    }

    /// <summary>
    /// Executes a delete job to remove all relationships, twins, and models.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="options">The delete job options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The delete job result.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured or job ID already exists.</exception>
    /// <exception cref="ArgumentException">Thrown when job ID is null or empty.</exception>
    public async virtual Task<JobRecord> DeleteAllAsync(
        string jobId,
        DeleteJobOptions? options,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(jobId))
            throw new ArgumentException("Job ID cannot be null or empty", nameof(jobId));

        if (JobService == null)
            throw new InvalidOperationException("Job service is not configured");

        // Check if job already exists
        var existingJob = await JobService.GetJobAsync(jobId, cancellationToken);
        if (existingJob != null)
        {
            throw new InvalidOperationException($"Job with ID {jobId} already exists");
        }

        // Create job record first
        await JobService.CreateJobAsync(jobId, "delete", new { }, cancellationToken);

        // Then acquire distributed lock for the job
        if (!await JobService.TryAcquireJobLockAsync(jobId, cancellationToken: cancellationToken))
        {
            throw new InvalidOperationException($"Failed to acquire lock for job {jobId}");
        }

        if (!_jobExecutions.TryBegin(jobId))
        {
            await JobService.ReleaseJobLockAsync(
                jobId,
                CancellationToken.None,
                reason: "delete not started: already executing on this instance"
            );
            throw new AgeDigitalTwins.Exceptions.JobAlreadyRunningException(jobId);
        }

        try
        {
            // Execute the delete job
            return await DeleteJob.ExecuteWithCheckpointAsync(
                this,
                jobId,
                checkpoint: null,
                options: options ?? new DeleteJobOptions(),
                cancellationToken
            );
        }
        finally
        {
            _jobExecutions.End(jobId);
            await JobService.ReleaseJobLockAsync(
                jobId,
                cancellationToken,
                reason: "delete job execution finished"
            );
        }
    }

    /// <summary>
    /// Gets a delete job by ID.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>The job record if found; otherwise null.</returns>
    public async virtual Task<JobRecord?> GetDeleteJobAsync(string jobId)
    {
        return await JobService.GetJobAsync(jobId);
    }

    /// <summary>
    /// Gets a delete job by ID (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>The job record if found; otherwise null.</returns>
    public virtual JobRecord? GetDeleteJob(string jobId)
    {
        return GetDeleteJobAsync(jobId).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Lists all delete jobs.
    /// </summary>
    /// <returns>A collection of all delete jobs.</returns>
    public async virtual Task<IEnumerable<JobRecord>> GetDeleteJobsAsync()
    {
        return await JobService.ListJobsAsync("delete");
    }

    /// <summary>
    /// Cancels a delete job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and cancellation was requested; otherwise false.</returns>
    /// <exception cref="InvalidOperationException">Thrown when job service is not configured.</exception>
    public async virtual Task<bool> CancelDeleteJobAsync(string jobId)
    {
        try
        {
            // Set status to Cancelling to signal the running job to stop gracefully
            // The job itself will set the status to Cancelled when it actually stops
            return await JobService.UpdateJobStatusAsync(jobId, JobStatus.Cancelling);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Cancels a delete job (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and cancellation was requested; otherwise false.</returns>
    public virtual bool CancelDeleteJob(string jobId)
    {
        return CancelDeleteJobAsync(jobId).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Deletes a delete job from the job store.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and deleted; otherwise false.</returns>
    public async virtual Task<bool> DeleteDeleteJobAsync(string jobId)
    {
        try
        {
            await JobService.DeleteJobAsync(jobId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes a delete job from the job store (synchronous version).
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if the job was found and deleted; otherwise false.</returns>
    public virtual bool DeleteDeleteJob(string jobId)
    {
        return DeleteDeleteJobAsync(jobId).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Resumes a previously interrupted import job using the distributed locking mechanism.
    /// This method should be called when a job needs to be resumed, potentially on a different instance.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The job record if the job was resumed successfully; otherwise null.</returns>
    public async Task<JobRecord?> ResumeImportJobAsync(
        string jobId,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            throw new ArgumentException("Job ID cannot be null or empty.", nameof(jobId));

        // Check if the job exists and is in a resumable state
        var existingJob = await JobService.GetJobAsync(jobId, cancellationToken);
        if (existingJob == null)
        {
            return null;
        }

        // Only resume jobs that are in running state or have failed due to instance failure
        if (existingJob.Status != JobStatus.Running && existingJob.Status != JobStatus.Failed)
        {
            return existingJob;
        }

        // Try to acquire the distributed lock
        var lockAcquired = await JobService.TryAcquireJobLockAsync(
            jobId,
            cancellationToken: cancellationToken
        );
        if (!lockAcquired)
        {
            // Job is already being processed by another instance
            return existingJob;
        }

        try
        {
            // Check if we have a checkpoint to resume from
            var checkpoint = await JobService.LoadCheckpointAsync(jobId, cancellationToken);
            if (checkpoint == null)
            {
                // No checkpoint available, cannot resume
                return existingJob;
            }

            // For resuming, we need the original input stream - this would typically
            // come from a stored location (e.g., blob storage, file system)
            // For now, we'll return the existing job and let the caller handle providing the stream
            return existingJob;
        }
        finally
        {
            // Release the lock if we're not going to process the job
            await JobService.ReleaseJobLockAsync(jobId, cancellationToken);
        }
    }

    /// <summary>
    /// Returns true when this process is currently executing the specified job.
    /// </summary>
    /// <remarks>
    /// This is the local half of the re-entrancy guard: the distributed lock answers
    /// "is anybody running it", this answers "are *we* running it". The background
    /// resumption service uses it to skip jobs its own replica is executing.
    /// </remarks>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>True if this process is executing the job; otherwise false.</returns>
    public bool IsJobExecutingLocally(string jobId) => _jobExecutions.IsRunning(jobId);

    /// <summary>
    /// Checks if a job is currently locked by another instance.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the job is locked by another instance; otherwise false.</returns>
    public async Task<bool> IsJobLockedByAnotherInstanceAsync(
        string jobId,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            return false;

        var lockInfo = await JobService.GetJobLockInfoAsync(jobId, cancellationToken);
        return lockInfo != null && !lockInfo.IsExpired;
    }

    /// <summary>
    /// Gets information about the job lock.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Lock information if available; otherwise null.</returns>
    public async Task<JobLockInfo?> GetJobLockInfoAsync(
        string jobId,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            return null;

        return await JobService.GetJobLockInfoAsync(jobId, cancellationToken);
    }

    /// <summary>
    /// Gets all jobs that should be resumed on startup.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A list of job records that need to be resumed.</returns>
    public async Task<List<JobRecord>> GetJobsToResumeAsync(
        CancellationToken cancellationToken = default
    )
    {
        return await JobService.GetJobsToResumeAsync(cancellationToken);
    }

    /// <summary>
    /// Resumes a specific import job from its checkpoint.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Locking: if this instance already owns the job lock, it is used as-is.
    /// Otherwise the lock is acquired here when it is free or expired. A lock held
    /// (unexpired) by another instance is rejected with
    /// <see cref="InvalidOperationException"/> — the job is being processed
    /// elsewhere and resuming it here would corrupt the checkpoint position and
    /// double-append to the output blob.
    /// </para>
    /// <para>
    /// The lock acquired here is released when execution finishes. Callers that
    /// pre-acquired the lock (for example the background resumption service)
    /// keep ownership after this call returns and must release it themselves —
    /// detect that case with <c>JobService.IsJobLockedByCurrentInstanceAsync</c>
    /// before calling, or simply always release afterwards: releasing a lock
    /// this instance no longer owns is a no-op in the job store.
    /// </para>
    /// </remarks>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="inputStream">The input stream containing ND-JSON data.</param>
    /// <param name="outputStream">The output stream for logging and progress.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The updated job record.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="jobId"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="inputStream"/> or <paramref name="outputStream"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the job is locked (unexpired) by another instance, or when the
    /// job record does not exist. Mapped to HTTP 400 by the REST API.
    /// </exception>
    public async Task<JobRecord> ResumeImportJobAsync(
        string jobId,
        Stream inputStream,
        Stream outputStream,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(jobId))
            throw new ArgumentException("Job ID cannot be null or empty.", nameof(jobId));

        if (inputStream == null)
            throw new ArgumentNullException(nameof(inputStream));

        if (outputStream == null)
            throw new ArgumentNullException(nameof(outputStream));

        // Re-entrancy guard (#137). The distributed lock is process-wide, so an expired
        // lease lets this replica's own resumption service try to resume a job this
        // replica is still executing — two writers on one checkpoint and one output log.
        // Refuse before touching the lock; the caller skips the job instead.
        if (!_jobExecutions.TryBegin(jobId))
        {
            throw new AgeDigitalTwins.Exceptions.JobAlreadyRunningException(jobId);
        }

        // Ownership check + acquire-on-demand (#135).
        //
        // The previous guard required a lock owned by this instance
        // (`lockInfo?.IsExpired != false` → throw) but never acquired one.
        // The HTTP resume endpoint never pre-acquires a lock either — it only
        // rejects jobs locked by *another* instance — so a manual
        // `POST /jobs/imports/{id}/resume` against a Failed job whose lock was
        // free/expired could never succeed: the client always 400'd with
        // "not locked by this instance". Only the background resumption service,
        // which acquires the lock before calling, could resume.
        //
        // Acquire the lock here when it is free or expired; reject only a live
        // lock owned by another instance. `TryAcquireJobLockAsync` already
        // implements exactly that predicate (free or expired lease), and throws
        // InvalidOperationException when the job record does not exist.
        var lockAcquiredHere = false;

        try
        {
            if (!await JobService.IsJobLockedByCurrentInstanceAsync(jobId, cancellationToken))
            {
                var acquired = await JobService.TryAcquireJobLockAsync(
                    jobId,
                    cancellationToken: cancellationToken
                );
                if (!acquired)
                {
                    throw new InvalidOperationException(
                        $"Job {jobId} is locked by another instance and cannot be resumed here."
                    );
                }

                lockAcquiredHere = true;
            }

            // Load checkpoint for this job - if none exists, start from the beginning
            var checkpoint = await JobService.LoadCheckpointAsync(jobId, cancellationToken);
            if (checkpoint == null)
            {
                // No checkpoint found - restart the job from the beginning
                // This can happen if the job was interrupted before any checkpoint was saved
                checkpoint = new ImportJobCheckpoint { JobId = jobId };
            }

            // Resume execution from checkpoint
            var options = new ImportJobOptions
            {
                BatchSize = DefaultBatchSize,
                CheckpointInterval = DefaultCheckpointInterval,
            };

            var result = await StreamingImportJob.ExecuteWithCheckpointAsync(
                this,
                inputStream,
                outputStream,
                jobId,
                checkpoint,
                options,
                cancellationToken
            );

            // Update job record with final result
            await JobService.UpdateJobStatusAsync(
                jobId,
                result.Status,
                resultData: new
                {
                    modelsCreated = result.ModelsCreated,
                    twinsCreated = result.TwinsCreated,
                    relationshipsCreated = result.RelationshipsCreated,
                    errorCount = result.ErrorCount,
                    resumed = true,
                    resumedAt = DateTime.UtcNow,
                },
                errorData: result.Error,
                cancellationToken: cancellationToken
            );

            return result;
        }
        finally
        {
            _jobExecutions.End(jobId);

            // Only release a lock acquired by this call. A pre-acquired lock
            // (background resumption service) stays with its owner.
            if (lockAcquiredHere)
            {
                await JobService.ReleaseJobLockAsync(
                    jobId,
                    CancellationToken.None,
                    reason: "resume execution finished"
                );
            }
        }
    }

    /// <summary>
    /// Determines if an exception is fatal and should immediately mark the job as failed.
    /// Fatal exceptions are those that prevent the job from continuing or indicate system-level failures.
    /// </summary>
    /// <param name="ex">The exception to evaluate.</param>
    /// <returns>True if the exception is fatal; otherwise false.</returns>
    private static bool IsFatalException(Exception ex)
    {
        // Configuration and validation errors are fatal
        if (ex is ArgumentException)
            return true;

        if (ex is InvalidOperationException invalidOp)
        {
            if (
                invalidOp.Message.Contains("Job service is not configured")
                || invalidOp.Message.Contains("Failed to acquire lock")
            )
            {
                return true;
            }
        }

        // Database connectivity issues are NOT fatal - they should allow resumption
        if (ex is Exceptions.DatabaseConnectivityException)
            return false;

        // Processing exceptions from batch operations are NOT fatal
        // These should be handled by the job's error counting logic
        if (ex.Message.Contains("batch"))
            return false;

        // All other exceptions are considered non-fatal by default
        // This allows the job's own error handling to determine the final status
        return false;
    }
}
