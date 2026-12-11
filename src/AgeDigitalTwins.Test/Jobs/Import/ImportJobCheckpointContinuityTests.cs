using System.Text;
using AgeDigitalTwins.Jobs;
using AgeDigitalTwins.Models;
using AgeDigitalTwins.Test.Infrastructure;
using Xunit.Abstractions;

namespace AgeDigitalTwins.Test.Jobs.Import;

/// <summary>
/// Verifies that an import checkpoint never points past a line that has not been committed to
/// the graph. A resume starts at LineNumber + 1, so a checkpoint written while a batch is still
/// pending would silently skip that batch: the lines are neither written nor counted as errors
/// (issue #141 — 46 relationships missing after a resumed run reported Succeeded).
/// </summary>
[Trait("Category", "Integration")]
public class ImportJobCheckpointContinuityTests : ImportJobTestBase
{
    private const int TwinCount = 100;
    private const int RelationshipCount = 400;
    private const string ModelId = "dtmi:example:ContinuityModel;1";

    // Layout of the generated ND-JSON:
    // 1 Header marker, 2 header data, 3 Models marker, 4 model,
    // 5 Twins marker, 6..(5+TwinCount) twins, (6+TwinCount) Relationships marker, then the rest.
    private const int TwinsMarkerLine = 5;
    private const int RelationshipsMarkerLine = 6 + TwinCount;

    public ImportJobCheckpointContinuityTests(ITestOutputHelper output)
        : base(output) { }

    [Fact]
    public async Task Checkpoint_ShouldOnlyFollowCommittedLines_WhileImporting()
    {
        // Arrange
        var jobId = GenerateJobId("checkpoint-continuity");
        var options = CreateDefaultOptions();
        // A checkpoint interval that is coprime with the batch size keeps the old code writing
        // checkpoints while a batch was still pending.
        options.BatchSize = 10;
        options.CheckpointInterval = 7;
        options.HeartbeatInterval = TimeSpan.FromMilliseconds(200);

        var captured = new Dictionary<string, ImportJobCheckpoint>();

        try
        {
            using var inputStream = CreateTestImportStream(BuildNdJson());
            using var outputStream = new MemoryStream();

            // Act — poll the persisted checkpoint while the import runs.
            var importTask = Client.ImportGraphAsync(jobId, inputStream, outputStream, options);

            while (!importTask.IsCompleted)
            {
                var checkpoint = await Client.JobService.LoadCheckpointAsync(jobId);
                if (checkpoint != null)
                {
                    captured[
                        $"{checkpoint.CurrentSection}:{checkpoint.LineNumber}"
                    ] = checkpoint;
                }

                await Task.Delay(5);
            }

            var result = await importTask;

            // Assert — the import itself is complete.
            JobAssertions.AssertJobStatus(result, JobStatus.Succeeded);
            Assert.Equal(TwinCount, result.TwinsCreated);
            Assert.Equal(RelationshipCount, result.RelationshipsCreated);
            Assert.Equal(0, result.ErrorCount);

            Assert.True(
                captured.Count >= 3,
                $"Expected several persisted checkpoints mid-import, captured {captured.Count}."
            );

            foreach (var checkpoint in captured.Values)
            {
                Output.WriteLine(
                    $"checkpoint section={checkpoint.CurrentSection} line={checkpoint.LineNumber} "
                        + $"twins={checkpoint.TwinsProcessed} relationships={checkpoint.RelationshipsProcessed} "
                        + $"dataLinesRead={checkpoint.DataLinesRead}"
                );

                // The checkpoint may only sit on a line whose input was already written: every
                // consumed line must be accounted for by a committed line.
                Assert.Equal(
                    checkpoint.TwinsProcessed + checkpoint.RelationshipsProcessed,
                    checkpoint.DataLinesRead
                );

                switch (checkpoint.CurrentSection)
                {
                    case CurrentSection.Twins:
                        Assert.Equal(
                            TwinsMarkerLine + checkpoint.TwinsProcessed,
                            checkpoint.LineNumber
                        );
                        break;
                    case CurrentSection.Relationships:
                        Assert.Equal(
                            RelationshipsMarkerLine + checkpoint.RelationshipsProcessed,
                            checkpoint.LineNumber
                        );
                        break;
                }
            }
        }
        finally
        {
            await CleanupImportJobAsync(jobId);
        }
    }

    private static string BuildNdJson()
    {
        var builder = new StringBuilder();
        builder.AppendLine("{\"Section\": \"Header\"}");
        builder.AppendLine(
            "{\"fileVersion\": \"1.0.0\", \"author\": \"test\", \"organization\": \"test\"}"
        );
        builder.AppendLine("{\"Section\": \"Models\"}");
        builder.AppendLine(
            $"{{\"@id\":\"{ModelId}\",\"@type\":\"Interface\",\"@context\":\"dtmi:dtdl:context;2\","
                + "\"contents\":[{\"@type\":\"Relationship\",\"name\":\"relatesTo\",\"target\":\"dtmi:example:ContinuityModel;1\"}]}"
        );
        builder.AppendLine("{\"Section\": \"Twins\"}");
        for (var i = 0; i < TwinCount; i++)
        {
            builder.AppendLine(
                $"{{\"$dtId\":\"continuity-twin-{i}\",\"$metadata\":{{\"$model\":\"{ModelId}\"}}}}"
            );
        }

        builder.AppendLine("{\"Section\": \"Relationships\"}");
        for (var i = 0; i < RelationshipCount; i++)
        {
            builder.AppendLine(
                $"{{\"$sourceId\":\"continuity-twin-{i % TwinCount}\","
                    + $"\"$relationshipId\":\"continuity-rel-{i}\","
                    + $"\"$targetId\":\"continuity-twin-{(i + 1) % TwinCount}\","
                    + "\"$relationshipName\":\"relatesTo\"}"
            );
        }

        return builder.ToString();
    }
}
