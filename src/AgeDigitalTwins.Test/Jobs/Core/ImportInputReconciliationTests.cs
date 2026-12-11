using System.Text;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Models;
using Xunit;

namespace AgeDigitalTwins.Test.Jobs.Core;

/// <summary>
/// Unit tests for the import input reconciliation that stops a resumed run from reporting
/// success while input lines were never written (issue #141).
/// The numbers mirror the reported incident: 117,765 twins and 73,701 relationship lines in,
/// with 46 relationships missing and errorCount 0.
/// </summary>
[Trait("Category", "Unit")]
public class ImportInputReconciliationTests
{
    private const int Twins = 117_765;
    private const int RelationshipLines = 73_701;

    [Fact]
    public void CountUnaccountedInputLines_ReturnsZero_WhenEveryLineWasWritten()
    {
        var result = CreateResult(Twins, RelationshipLines, errors: 0);

        var unaccounted = StreamingImportJob.CountUnaccountedInputLines(
            result,
            Twins + RelationshipLines
        );

        Assert.Equal(0, unaccounted);
    }

    [Fact]
    public void CountUnaccountedInputLines_ReportsTheGap_WhenLinesWereSkipped()
    {
        var result = CreateResult(Twins, RelationshipLines - 46, errors: 0);

        var unaccounted = StreamingImportJob.CountUnaccountedInputLines(
            result,
            Twins + RelationshipLines
        );

        Assert.Equal(46, unaccounted);
    }

    [Fact]
    public void CountUnaccountedInputLines_DoesNotCountRecordedErrorsAsUnaccounted()
    {
        var result = CreateResult(twins: 10, relationships: 10, errors: 5);

        Assert.Equal(0, StreamingImportJob.CountUnaccountedInputLines(result, 25));
    }

    [Fact]
    public async Task ReconcileInputLinesAsync_StopsARunWithMissingInputFromReportingSucceeded()
    {
        var result = CreateResult(Twins, RelationshipLines - 46, errors: 0);
        using var log = new MemoryStream();

        await StreamingImportJob.ReconcileInputLinesAsync(
            result,
            Twins + RelationshipLines,
            log,
            "job-with-gap",
            CancellationToken.None
        );
        StreamingImportJob.DetermineFinalJobStatus(result);

        Assert.Equal(46, result.ErrorCount);
        Assert.Equal("InputLinesNotPersisted", result.Error?.Code);
        Assert.Equal(JobStatus.PartiallySucceeded, result.Status);

        log.Position = 0;
        using var reader = new StreamReader(log);
        var logged = await reader.ReadToEndAsync();
        Assert.Contains("unaccountedLines", logged);
    }

    [Fact]
    public async Task ReconcileInputLinesAsync_LeavesACleanRunUntouched()
    {
        var result = CreateResult(Twins, RelationshipLines, errors: 0);
        using var log = new MemoryStream();

        await StreamingImportJob.ReconcileInputLinesAsync(
            result,
            Twins + RelationshipLines,
            log,
            "clean-job",
            CancellationToken.None
        );
        StreamingImportJob.DetermineFinalJobStatus(result);

        Assert.Equal(0, result.ErrorCount);
        Assert.Null(result.Error);
        Assert.Equal(JobStatus.Succeeded, result.Status);
        Assert.Equal(0, log.Length);
    }

    private static JobRecord CreateResult(int twins, int relationships, int errors) =>
        new()
        {
            Id = "reconciliation-test",
            JobType = "import",
            TwinsCreated = twins,
            RelationshipsCreated = relationships,
            ErrorCount = errors,
        };
}
