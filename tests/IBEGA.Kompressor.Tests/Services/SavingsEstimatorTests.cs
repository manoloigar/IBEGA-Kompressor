using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class SavingsEstimatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "IBEGA_Estimate_" + Guid.NewGuid().ToString("N"));

    public SavingsEstimatorTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void Estimate_Pdf_DependsOnPower()
    {
        Assert.Equal(22, SavingsEstimator.EstimatePercent(["informe.pdf"], CompressionPower.Balanced));
        Assert.Equal(12, SavingsEstimator.EstimatePercent(["informe.pdf"], CompressionPower.Fast));
        Assert.Equal(30, SavingsEstimator.EstimatePercent(["informe.pdf"], CompressionPower.Maximum));
    }

    [Fact]
    public void Estimate_WeightsByFileSize()
    {
        var pdf = Path.Combine(_dir, "a.pdf");
        var bmp = Path.Combine(_dir, "b.bmp");
        File.WriteAllBytes(pdf, new byte[1000]);
        File.WriteAllBytes(bmp, new byte[3000]);

        var percent = SavingsEstimator.EstimatePercent([pdf, bmp], CompressionPower.Balanced);

        Assert.Equal(58, percent);
    }

    [Fact]
    public void Estimate_MaximumPower_DoesNotExceed90()
    {
        Assert.Equal(90, SavingsEstimator.EstimatePercent(["foto.bmp"], CompressionPower.Maximum));
    }

    [Fact]
    public void MeasureBytes_IncludesNestedFiles()
    {
        var folder = Path.Combine(_dir, "carpeta");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllBytes(Path.Combine(folder, "a.txt"), new byte[10]);
        File.WriteAllBytes(Path.Combine(folder, "sub", "b.txt"), new byte[25]);

        Assert.Equal(35, SavingsEstimator.MeasureBytes([folder]));
        Assert.Equal(16, SavingsEstimator.EstimatePercent([folder], CompressionPower.Balanced));
    }
}
