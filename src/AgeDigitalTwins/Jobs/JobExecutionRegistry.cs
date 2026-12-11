using System;
using System.Collections.Concurrent;

namespace AgeDigitalTwins.Jobs;

/// <summary>
/// Records which jobs this process is currently executing.
/// </summary>
/// <remarks>
/// <para>
/// The distributed lock in <c>jobs</c> is the source of truth for "somebody is working
/// on this job". It cannot answer "is *this* process already working on it?": every
/// <see cref="JobService"/> in a process shares one instance id, so once a lease
/// expires a replica's own resumption service happily "takes over" a job that the same
/// replica is still running — two writers, two output streams, one checkpoint (#137).
/// </para>
/// <para>
/// This registry closes that hole. It is deliberately in-memory and per client
/// instance — the API holds a single client per process, so in practice it is one
/// registry per process. It is a re-entrancy guard, not a lock: an abandoned entry
/// (process crash) disappears with the process, and correctness still rests on the
/// database lease.
/// </para>
/// </remarks>
public sealed class JobExecutionRegistry
{
    private readonly ConcurrentDictionary<string, byte> _running = new(StringComparer.Ordinal);

    /// <summary>
    /// Marks a job as executing on this process.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    /// <returns>
    /// True when the caller now owns the execution slot; false when this process is
    /// already executing the job.
    /// </returns>
    public bool TryBegin(string jobId)
    {
        if (string.IsNullOrEmpty(jobId))
            return false;

        return _running.TryAdd(jobId, 0);
    }

    /// <summary>
    /// Releases the execution slot for a job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    public void End(string jobId)
    {
        if (string.IsNullOrEmpty(jobId))
            return;

        _running.TryRemove(jobId, out _);
    }

    /// <summary>
    /// Returns true when this process is currently executing the job.
    /// </summary>
    /// <param name="jobId">The job identifier.</param>
    public bool IsRunning(string jobId) =>
        !string.IsNullOrEmpty(jobId) && _running.ContainsKey(jobId);
}
