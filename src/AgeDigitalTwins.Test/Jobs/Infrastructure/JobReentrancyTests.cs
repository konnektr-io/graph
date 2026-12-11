using System;
using System.Threading.Tasks;
using AgeDigitalTwins.Exceptions;
using AgeDigitalTwins.Test.Infrastructure;
using Xunit.Abstractions;

namespace AgeDigitalTwins.Test.Jobs.Infrastructure;

/// <summary>
/// Regression tests for in-process job re-entrancy (#137).
///
/// Every <see cref="AgeDigitalTwins.Jobs.JobService"/> in a process shares one instance
/// id, so a momentarily expired lease makes the distributed lock useless as a guard
/// against the process itself: its own resumption service "acquires" the expired lease
/// and starts a second execution of a job that is still running. That is how one run
/// kept writing while another run's append failed with 412 and the row was marked
/// failed. <see cref="AgeDigitalTwins.Jobs.JobExecutionRegistry"/> now refuses the
/// second execution.
/// </summary>
[Trait("Category", "Integration")]
public class JobReentrancyTests : ImportJobTestBase
{
    public JobReentrancyTests(ITestOutputHelper output)
        : base(output) { }

    [Fact]
    public async Task ResumeImportJobAsync_ShouldReject_WhenSameProcessIsExecutingTheJob()
    {
        var jobId = GenerateJobId("reentrancy");

        // Hold the background task at stream creation so the job is Running and
        // registered as locally executing without having processed anything yet.
        var gate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        try
        {
            Func<CancellationToken, Task<(Stream Input, Stream Output)>> factory = async _ =>
            {
                await gate.Task;
                var input = new MemoryStream(
                    System.Text.Encoding.UTF8.GetBytes(
                        "{\"Section\":\"Header\"}\n{\"fileVersion\":\"1.0.0\"}\n"
                    )
                );
                return (input, new MemoryStream());
            };

            await Client.ImportGraphAsync(
                jobId,
                factory,
                options: null,
                request: (object?)null,
                executeInBackground: true
            );

            Assert.True(
                Client.IsJobExecutingLocally(jobId),
                "a background import must be registered as executing on this instance"
            );

            var input = new MemoryStream(
                System.Text.Encoding.UTF8.GetBytes(
                    "{\"Section\":\"Header\"}\n{\"fileVersion\":\"1.0.0\"}\n"
                )
            );
            await using (input)
            await using (var output = new MemoryStream())
            {
                await Assert.ThrowsAsync<JobAlreadyRunningException>(() =>
                    Client.ResumeImportJobAsync(jobId, input, output)
                );
            }

            Output.WriteLine("✓ Resume refused while the same instance is executing the job");
        }
        finally
        {
            gate.TrySetResult();

            // Let the background run finish before the fixture drops the graph.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var job = await Client.GetImportJobAsync(jobId);
                if (job == null || job.Status != Models.JobStatus.Running)
                {
                    break;
                }

                await Task.Delay(100);
            }

            await CleanupImportJobAsync(jobId);
        }
    }
}
