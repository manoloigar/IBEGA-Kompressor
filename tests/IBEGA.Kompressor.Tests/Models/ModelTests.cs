using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Tests.Models;

/// <summary>
/// Tests para los modelos del dominio.
/// </summary>
public class CompressionResultTests
{
    [Fact]
    public void Successful_SetsCorrectProperties()
    {
        var result = CompressionResult.Successful(
            outputPath: "output.pdf",
            originalSize: 1000,
            compressedSize: 600,
            originalHash: "abc123",
            compressedHash: "def456",
            duration: TimeSpan.FromSeconds(2));

        Assert.True(result.Success);
        Assert.Equal("output.pdf", result.OutputPath);
        Assert.Equal(1000, result.OriginalSizeBytes);
        Assert.Equal(600, result.CompressedSizeBytes);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public void Failure_SetsCorrectProperties()
    {
        var result = CompressionResult.Failure("Something failed", 1000);

        Assert.False(result.Success);
        Assert.Equal("Something failed", result.ErrorMessage);
        Assert.Equal(1000, result.OriginalSizeBytes);
        Assert.Null(result.OutputPath);
    }

    [Theory]
    [InlineData(1000, 600, 40.0)]   // 40% reduction
    [InlineData(1000, 1000, 0.0)]   // No reduction
    [InlineData(1000, 0, 100.0)]    // Full reduction
    [InlineData(0, 0, 0.0)]         // Zero division protection
    public void CompressionRatio_CalculatesCorrectly(long original, long compressed, double expected)
    {
        var result = CompressionResult.Successful(
            "output", original, compressed, "h1", "h2", TimeSpan.Zero);

        Assert.Equal(expected, result.CompressionRatio);
    }
}

public class CompressionJobTests
{
    [Fact]
    public void NewJob_HasUniqueId()
    {
        var job1 = new CompressionJob { InputPaths = ["a.pdf"], OutputPath = "b.pdf" };
        var job2 = new CompressionJob { InputPaths = ["a.pdf"], OutputPath = "b.pdf" };

        Assert.NotEqual(job1.Id, job2.Id);
    }

    [Fact]
    public void NewJob_DefaultsPending()
    {
        var job = new CompressionJob { InputPaths = ["a.pdf"], OutputPath = "b.pdf" };
        Assert.Equal(CompressionJobStatus.Pending, job.Status);
    }

    [Fact]
    public void FileName_ExtractsFromPath()
    {
        var job = new CompressionJob
        {
            InputPaths = [@"C:\Users\test\Documents\report.pdf"],
            OutputPath = "output.pdf"
        };

        Assert.Equal("report.pdf", job.FileName);
    }

    [Fact]
    public void StatusDetail_Completed_ShowsSavings()
    {
        var job = new CompressionJob
        {
            InputPaths = ["a.bmp"],
            OutputPath = "a.png",
            OriginalSizeBytes = 1000,
            CompressedSizeBytes = 400,
            Status = CompressionJobStatus.Completed
        };

        Assert.Contains("Ahorro real 60%", job.StatusDetail);
    }

    [Fact]
    public void StatusDetail_Pending_ShowsEstimateBeforeCompression()
    {
        var job = new CompressionJob
        {
            InputPaths = ["informe.pdf"],
            OutputPath = "informe_compressed.pdf",
            OriginalSizeBytes = 2048,
            EstimatedSavingsPercent = 22
        };

        Assert.Contains("Ahorro estimado ~22%", job.StatusDetail);
        Assert.DoesNotContain("Ahorro real", job.StatusDetail);
    }

    [Fact]
    public void StatusDetail_Skipped_ShowsNoImprovement()
    {
        var job = new CompressionJob
        {
            InputPaths = ["secreto.pdf"],
            OutputPath = "secreto_compressed.pdf",
            Status = CompressionJobStatus.Skipped,
            ErrorMessage = "Sin mejora"
        };

        Assert.Equal("Sin mejora", job.StatusDetail);
    }
}

public class ValidationReportTests
{
    [Fact]
    public void Valid_CreatesCorrectReport()
    {
        var report = ValidationReport.Valid("file.pdf", 1024, "abc123");

        Assert.True(report.IsValid);
        Assert.True(report.HasValidSize);
        Assert.True(report.HasValidHeaders);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void Invalid_CreatesCorrectReport()
    {
        var report = ValidationReport.Invalid("file.pdf", "Issue 1", "Issue 2");

        Assert.False(report.IsValid);
        Assert.Equal(2, report.Issues.Count);
        Assert.Contains("Issue 1", report.Issues);
    }
}
