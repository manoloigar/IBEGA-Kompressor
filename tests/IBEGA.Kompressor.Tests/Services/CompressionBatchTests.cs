using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class CompressionBatchTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 4)]
    [InlineData(16, 4)]
    [InlineData(0, 1)]
    public void DegreeOfParallelism_CapsAtFourAndNeverZero(int cores, int expected)
    {
        Assert.Equal(expected, CompressionBatch.DegreeOfParallelism(cores));
    }

    [Fact]
    public async Task RunAsync_RespectsDegreeAndKeepsOutputNamesDistinct()
    {
        var allocator = new OutputPathAllocator();
        var desired = Path.Combine(Path.GetTempPath(), "lote-" + Guid.NewGuid().ToString("N") + ".pdf");
        var jobs = Enumerable.Range(0, 6)
            .Select(_ => new CompressionJob { InputPaths = [desired], OutputPath = desired })
            .ToArray();
        var current = 0;
        var max = 0;
        var gate = new object();

        try
        {
            var results = await CompressionBatch.RunAsync(
                jobs,
                async (job, token, _) =>
                {
                    job.OutputPath = allocator.Reserve(job.OutputPath);
                    lock (gate)
                    {
                        current++;
                        max = Math.Max(max, current);
                    }

                    await Task.Delay(80, token);
                    lock (gate)
                    {
                        current--;
                    }

                    return CompressionResult.Successful(job.OutputPath, 10, 8, "", "", TimeSpan.Zero);
                },
                CancellationToken.None,
                degreeOfParallelism: 2);

            Assert.Equal(6, results.Count);
            Assert.Equal(2, max);
            Assert.Equal(6, results.Select(result => result.OutputPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        finally
        {
            foreach (var job in jobs)
            {
                allocator.Release(job.OutputPath);
            }
        }
    }

    [Fact]
    public async Task RunAsync_Cancellation_DoesNotStartQueuedWork()
    {
        var jobs = Enumerable.Range(0, 3)
            .Select(index => new CompressionJob
            {
                InputPaths = [$"archivo-{index}.pdf"],
                OutputPath = $"archivo-{index}_compressed.pdf"
            })
            .ToArray();
        var started = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var running = CompressionBatch.RunAsync(
            jobs,
            async (_, token, _) =>
            {
                var order = Interlocked.Increment(ref started);
                if (order == 1)
                {
                    firstEntered.TrySetResult();
                }

                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    return CompressionResult.Failure("cancelado");
                }

                return CompressionResult.Successful("x", 1, 1, "", "", TimeSpan.Zero);
            },
            cts.Token,
            degreeOfParallelism: 1);

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var results = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, started);
        var result = Assert.Single(results);
        Assert.False(result.Success);
    }
}
