using AgeDigitalTwins.Jobs;

namespace AgeDigitalTwins.Test.Jobs;

/// <summary>
/// Tests for the process-local re-entrancy guard used by import/delete execution
/// (#137). See <see cref="JobExecutionRegistry"/>.
/// </summary>
public class JobExecutionRegistryTests
{
    [Fact]
    public void TryBegin_ShouldSucceedOnlyOncePerJob()
    {
        var registry = new JobExecutionRegistry();

        Assert.False(registry.IsRunning("job-1"));
        Assert.True(registry.TryBegin("job-1"));
        Assert.True(registry.IsRunning("job-1"));

        // A second execution in the same process is exactly what must not happen.
        Assert.False(registry.TryBegin("job-1"));

        registry.End("job-1");
        Assert.False(registry.IsRunning("job-1"));
        Assert.True(registry.TryBegin("job-1"));
    }

    [Fact]
    public void TryBegin_ShouldTrackJobsIndependently()
    {
        var registry = new JobExecutionRegistry();

        Assert.True(registry.TryBegin("job-a"));
        Assert.True(registry.TryBegin("job-b"));
        Assert.False(registry.TryBegin("job-a"));

        registry.End("job-a");
        Assert.False(registry.IsRunning("job-a"));
        Assert.True(registry.IsRunning("job-b"));
    }

    [Fact]
    public void Registry_ShouldIgnoreEmptyJobIds()
    {
        var registry = new JobExecutionRegistry();

        Assert.False(registry.TryBegin(string.Empty));
        Assert.False(registry.IsRunning(null!));
        registry.End(string.Empty); // no throw
    }
}
