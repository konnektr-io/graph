using System;
using System.Threading.Tasks;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Test.Infrastructure;
using Xunit.Abstractions;

namespace AgeDigitalTwins.Test.Jobs.Infrastructure;

/// <summary>
/// Regression tests for the lock lease (#137).
///
/// Before the fix, <c>RenewJobLockHeartbeatAsync</c> only wrote
/// <c>lock_heartbeat_at</c> while every lease decision (acquisition, resumption,
/// expiry) compared <c>lock_acquired_at + lock_lease_duration</c> against the clock.
/// A perfectly healthy import therefore became resumable 5 minutes after it started:
/// the replica's own resumption service (or another replica) took the job over, two
/// writers raced on one checkpoint and one output log, and the resumed writer's first
/// append failed with Azure 412 ConditionNotMet.
///
/// These tests pin the contract: a heartbeating owner keeps the lock past the original
/// lease, and only a genuinely abandoned job becomes resumable.
/// </summary>
[Trait("Category", "Integration")]
public class LockLeaseRenewalTests : JobTestBase
{
    public LockLeaseRenewalTests(ITestOutputHelper output)
        : base(output) { }

    [Fact]
    public async Task RenewJobLockHeartbeatAsync_ShouldKeepLockPastOriginalLease()
    {
        var jobId = GenerateJobId("lease-renew");
        AgeDigitalTwinsClient? other = null;
        // Generous margins: CI runners pause, and a pause must not masquerade as an
        // expired lease. Original expiry 6 s; renewal at 2 s; check at 7 s — one second
        // clear of both the old deadline (must fail) and the renewed one (must hold).
        var lease = TimeSpan.FromSeconds(6);

        try
        {
            await Client.JobService.CreateJobAsync(jobId, "import", (object?)null);
            Assert.True(await Client.JobService.TryAcquireJobLockAsync(jobId, lease));

            // Renew while the original lease is still valid, as the heartbeat timer does.
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.True(await Client.JobService.RenewJobLockHeartbeatAsync(jobId));

            // Past the ORIGINAL expiry: without a renewed lease this job is up for grabs.
            await Task.Delay(TimeSpan.FromSeconds(5));

            var lockInfo = await Client.JobService.GetJobLockInfoAsync(jobId);
            Assert.NotNull(lockInfo);
            Assert.False(lockInfo!.IsExpired, "a renewed lease must not expire at the original deadline");
            Assert.True(await Client.JobService.IsJobLockedByCurrentInstanceAsync(jobId));

            var resumable = await Client.JobService.GetJobsToResumeAsync();
            Assert.DoesNotContain(resumable, job => job.Id == jobId);

            // A second replica must not be able to take over a live, heartbeating job.
            other = new AgeDigitalTwinsClient(
                Client.GetDataSource(),
                new AgeDigitalTwinsClientOptions { GraphName = Client.GetGraphName() }
            );
            Assert.False(await other.JobService.TryAcquireJobLockAsync(jobId));

            Output.WriteLine("✓ Renewal kept a live job locked past its original lease");
        }
        finally
        {
            await Client.JobService.ReleaseJobLockAsync(jobId);
            if (other != null)
            {
                await other.JobService.ReleaseJobLockAsync(jobId);
            }

            await CleanupJobAsync(jobId, "import");
        }
    }

    [Fact]
    public async Task RenewJobLockHeartbeatAsync_ShouldFailAndFreeJob_WhenLeaseAlreadyExpired()
    {
        // The fenced state: the owner stopped heartbeating past its lease. Renewal must
        // fail (so the run stops writing) and another replica must be able to take over.
        var jobId = GenerateJobId("lease-expired");
        AgeDigitalTwinsClient? other = null;

        try
        {
            await Client.JobService.CreateJobAsync(jobId, "import", (object?)null);
            Assert.True(
                await Client.JobService.TryAcquireJobLockAsync(
                    jobId,
                    TimeSpan.FromSeconds(1)
                )
            );

            await Task.Delay(TimeSpan.FromSeconds(2));

            Assert.False(await Client.JobService.RenewJobLockHeartbeatAsync(jobId));

            other = new AgeDigitalTwinsClient(
                Client.GetDataSource(),
                new AgeDigitalTwinsClientOptions { GraphName = Client.GetGraphName() }
            );
            Assert.True(await other.JobService.TryAcquireJobLockAsync(jobId));

            Output.WriteLine("✓ An abandoned lease fails renewal and can be taken over");
        }
        finally
        {
            await Client.JobService.ReleaseJobLockAsync(jobId);
            if (other != null)
            {
                await other.JobService.ReleaseJobLockAsync(jobId);
            }

            await CleanupJobAsync(jobId, "import");
        }
    }
}
