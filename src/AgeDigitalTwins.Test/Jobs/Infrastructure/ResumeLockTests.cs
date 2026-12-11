using System.Text;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Models;
using AgeDigitalTwins.Test.Infrastructure;
using Xunit.Abstractions;

namespace AgeDigitalTwins.Test.Jobs.Infrastructure;

/// <summary>
/// Regression tests for the manual-resume lock catch-22 (#135).
///
/// Before the fix, <c>AgeDigitalTwinsClient.ResumeImportJobAsync(jobId, streams)</c>
/// required a lock owned by the calling instance but never acquired one, and the
/// HTTP <c>POST /jobs/imports/{id}/resume</c> endpoint never pre-acquires a lock
/// either — so resuming a <c>Failed</c> job whose lock was free/expired always
/// failed with "not locked by this instance". Only the background resumption
/// service (which pre-acquires) could resume.
///
/// These tests pin the new contract:
///  1. Free lock → resume acquires on demand, executes, releases.
///  2. Live lock held by another instance → resume is rejected.
///  3. Pre-acquired lock (background-service pattern) → resume uses it and does
///     NOT release it (ownership stays with the caller).
/// </summary>
[Trait("Category", "Integration")]
public class ResumeLockTests : ImportJobTestBase
{
    public ResumeLockTests(ITestOutputHelper output)
        : base(output) { }

    private static (MemoryStream Input, MemoryStream Output) HeaderOnlyStreams()
    {
        var input = new MemoryStream(
            Encoding.UTF8.GetBytes("{\"Section\":\"Header\"}\n{\"fileVersion\":\"1.0.0\"}\n")
        );
        return (input, new MemoryStream());
    }

    [Fact]
    public async Task ResumeImportJobAsync_ShouldAcquireFreeLockAndSucceed()
    {
        // Arrange: a Failed job with NO lock held — the manual-resume case.
        var jobId = GenerateJobId("resume-free-lock");
        try
        {
            await Client.JobService.CreateJobAsync(jobId, "import", (object?)null);
            await Client.JobService.UpdateJobStatusAsync(jobId, JobStatus.Failed);

            var lockedBefore = await Client.JobService.GetJobLockInfoAsync(jobId);
            Assert.Null(lockedBefore);

            // Act
            var (input, output) = HeaderOnlyStreams();
            await using (input)
            await using (output)
            {
                var result = await Client.ResumeImportJobAsync(jobId, input, output);

                // Assert: executed to completion, lock released afterwards.
                Assert.NotNull(result);
                Assert.Equal(JobStatus.Succeeded, result.Status);
            }

            var lockedAfter = await Client.JobService.GetJobLockInfoAsync(jobId);
            Assert.Null(lockedAfter);
            Output.WriteLine("✓ Manual resume acquired a free lock, executed, and released it");
        }
        finally
        {
            await CleanupImportJobAsync(jobId);
        }
    }

    [Fact]
    public async Task ResumeImportJobAsync_ShouldReject_WhenLockedByAnotherInstance()
    {
        // Arrange: hold the lock from the test client (stands in for another
        // instance); a second client on the same graph has a different instance
        // id (per JobService construction) and must be rejected.
        var jobId = GenerateJobId("resume-locked-elsewhere");
        AgeDigitalTwinsClient? other = null;
        try
        {
            await Client.JobService.CreateJobAsync(jobId, "import", (object?)null);
            await Client.JobService.UpdateJobStatusAsync(jobId, JobStatus.Failed);

            var held = await Client.JobService.TryAcquireJobLockAsync(
                jobId,
                TimeSpan.FromMinutes(5)
            );
            Assert.True(held);

            other = new AgeDigitalTwinsClient(
                Client.GetDataSource(),
                new AgeDigitalTwinsClientOptions { GraphName = Client.GetGraphName() }
            );

            var (input, output) = HeaderOnlyStreams();
            await using (input)
            await using (output)
            {
                // Act & Assert
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    other.ResumeImportJobAsync(jobId, input, output)
                );
                Assert.Contains("locked by another instance", ex.Message);
            }

            Output.WriteLine("✓ Resume rejected while another instance holds the lock");
        }
        finally
        {
            await Client.JobService.ReleaseJobLockAsync(jobId);
            if (other != null)
            {
                await other.JobService.ReleaseJobLockAsync(jobId);
            }

            await CleanupImportJobAsync(jobId);
        }
    }

    [Fact]
    public async Task ResumeImportJobAsync_ShouldKeepPreAcquiredLock()
    {
        // Arrange: background-service pattern — caller pre-acquires, resume must
        // use it and leave ownership with the caller (no double-release).
        var jobId = GenerateJobId("resume-preacquired");
        try
        {
            await Client.JobService.CreateJobAsync(jobId, "import", (object?)null);
            await Client.JobService.UpdateJobStatusAsync(jobId, JobStatus.Failed);

            var acquired = await Client.JobService.TryAcquireJobLockAsync(jobId);
            Assert.True(acquired);

            // Act
            var (input, output) = HeaderOnlyStreams();
            await using (input)
            await using (output)
            {
                var result = await Client.ResumeImportJobAsync(jobId, input, output);
                Assert.Equal(JobStatus.Succeeded, result.Status);
            }

            // Assert: still ours — the resume did not release a lock it did not take.
            var stillOwned = await Client.JobService.IsJobLockedByCurrentInstanceAsync(jobId);
            Assert.True(stillOwned);
            Output.WriteLine("✓ Pre-acquired lock survived resume (caller still owns it)");
        }
        finally
        {
            await Client.JobService.ReleaseJobLockAsync(jobId);
            await CleanupImportJobAsync(jobId);
        }
    }
}
