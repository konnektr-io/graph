using System;

namespace AgeDigitalTwins.Exceptions;

/// <summary>
/// Thrown when a job is already executing on the current process and would otherwise
/// be started a second time.
/// </summary>
/// <remarks>
/// The distributed job lock is shared by every consumer in a process, so a lease that
/// expired for a moment (long GC pause, slow heartbeat write) makes a replica's own
/// resumption service "take over" a job that replica is still running: two writers,
/// two output streams, one checkpoint (#137). This exception is the re-entrancy guard
/// for that case. It is not a conflict between replicas — that one is reported as a
/// job locked by another instance.
/// </remarks>
public class JobAlreadyRunningException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JobAlreadyRunningException"/> class.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    public JobAlreadyRunningException(string jobId)
        : base(
            $"Job '{jobId}' is already running on this instance; refusing to start a second concurrent execution."
        )
    {
        JobId = jobId;
    }

    /// <summary>
    /// Gets the job identifier.
    /// </summary>
    public string JobId { get; }
}
