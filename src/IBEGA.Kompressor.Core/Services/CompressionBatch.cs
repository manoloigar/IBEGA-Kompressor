using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Ejecuta un lote con un tope de min(4, núcleos/2), sin bajar de un trabajo.
/// </summary>
public static class CompressionBatch
{
    public static int DegreeOfParallelism(int processorCount)
    {
        var cores = Math.Max(1, processorCount);
        return Math.Max(1, Math.Min(4, cores / 2));
    }

    public static async Task<IReadOnlyList<CompressionResult>> RunAsync(
        IReadOnlyList<CompressionJob> jobs,
        Func<CompressionJob, CancellationToken, IProgress<double>, Task<CompressionResult>> process,
        CancellationToken cancellationToken,
        int degreeOfParallelism,
        IProgress<double>? overallProgress = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(process);

        if (jobs.Count == 0)
        {
            return [];
        }

        var degree = Math.Max(1, degreeOfParallelism);
        var results = new CompressionResult?[jobs.Count];
        var fractions = new double[jobs.Count];
        var progressGate = new object();

        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, jobs.Count),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = degree,
                    CancellationToken = cancellationToken
                },
                async (index, token) =>
                {
                    var progress = new Progress<double>(value =>
                    {
                        lock (progressGate)
                        {
                            fractions[index] = Math.Clamp(value, 0, 1);
                            overallProgress?.Report(fractions.Sum() / jobs.Count);
                        }
                    });

                    results[index] = await process(jobs[index], token, progress).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Los trabajos ya lanzados terminan; los que no empezaron se quedan fuera.
        }

        return results.Where(static result => result != null).Select(static result => result!).ToArray();
    }
}
