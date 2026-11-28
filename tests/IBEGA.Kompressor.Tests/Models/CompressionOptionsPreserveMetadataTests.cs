using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Tests.Models;

public sealed class CompressionOptionsPreserveMetadataTests
{
    [Fact]
    public void Default_PreservesMetadata()
    {
        Assert.True(new CompressionOptions().PreserveMetadata);
        Assert.True(CompressionOptions.Default.PreserveMetadata);
        Assert.True(CompressionOptions.FromPower(CompressionPower.Fast).PreserveMetadata);
        Assert.True(CompressionOptions.FromQuality(10).PreserveMetadata);
    }
}
