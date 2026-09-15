using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class JpegCompressionServiceTests : IDisposable
{
    private readonly JpegCompressionService _service = new();
    private readonly string _testDir;

    public JpegCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_JpegTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    private async Task<string> CreateValidJpegAsync(string fileName, int width = 100, int height = 100, byte colorVal = 255)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);

        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i % colorVal);
        }
        bitmap.CopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels));

        using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
        }
        return file.Path;
    }

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("PHOTO.JPEG")]
    public void CanProcess_JpegExtension_ReturnsTrue(string path)
    {
        Assert.True(_service.CanProcess(path));
    }

    [Theory]
    [InlineData("image.png")]
    [InlineData("document.pdf")]
    [InlineData("archive.zip")]
    public void CanProcess_NonJpegExtension_ReturnsFalse(string path)
    {
        Assert.False(_service.CanProcess(path));
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(
            ["first.jpg", "second.jpg"],
            "output.jpg",
            CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.Contains("único archivo", result.ErrorMessage);
    }

    [Fact]
    public async Task CompressAsync_ValidJpeg_SmallerResultMaintainsFormatAndDimensions()
    {
        // 1. Arrange: Crear un JPEG de alta entropía (difícil de comprimir en calidad 100, pero se reducirá al comprimir al 80)
        var inputPath = await CreateValidJpegAsync("input.jpg", 500, 500, 255);
        var outputPath = Path.Combine(_testDir, "output.jpg");
        
        // 2. Act
        var result = await _service.CompressAsync(
            [inputPath],
            outputPath,
            new CompressionOptions { Quality = 10 }); // Calidad baja para forzar reducción

        // 3. Assert
        Assert.True(result.Success, $"La compresión falló: {result.ErrorMessage}");
        Assert.True(File.Exists(outputPath), "El archivo de salida no existe.");
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes, "El archivo no se redujo de tamaño.");
        
        // Verificar formato y dimensiones del resultado
        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.GetFileAsync("output.jpg");
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        
        Assert.Equal(500U, decoder.PixelWidth);
        Assert.Equal(500U, decoder.PixelHeight);
        Assert.Equal(BitmapDecoder.JpegDecoderId, decoder.DecoderInformation.CodecId);
    }

    [Fact]
    public async Task CompressAsync_ResultNotSmaller_ReturnsSkippedAndDeletesOutput()
    {
        // 1. Arrange: Crear un JPEG pequeño (fácil de comprimir)
        var inputPath = await CreateValidJpegAsync("input_small.jpg", 10, 10, 1);
        var outputPath = Path.Combine(_testDir, "output_skipped.jpg");
        
        // Escribir basura en output para simular un archivo temporal creado previamente
        File.WriteAllText(outputPath, "temp");

        // 2. Act: Intentar "comprimir" a calidad máxima para asegurar que crezca
        var result = await _service.CompressAsync(
            [inputPath],
            outputPath,
            new CompressionOptions { Quality = 100 });

        // 3. Assert
        Assert.False(result.Success);
        Assert.True(result.WasSkipped);
        Assert.Contains("descartó", result.ErrorMessage);
        
        // El servicio debió eliminar el archivo de salida candidato
        Assert.False(File.Exists(outputPath), "El archivo de salida debió ser eliminado.");
    }
}
