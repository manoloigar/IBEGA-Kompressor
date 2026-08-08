using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Implementación de IFileCategorizationService.
/// Detecta el tipo de archivo por extensión y confirma con magic bytes.
/// </summary>
public sealed class FileCategorizationService : IFileCategorizationService
{
    private static readonly Dictionary<string, FileCategory> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // PDF
        [".pdf"] = FileCategory.Pdf,

        // Imágenes
        [".jpg"] = FileCategory.Image,
        [".jpeg"] = FileCategory.Image,
        [".png"] = FileCategory.Image,
        [".webp"] = FileCategory.Image,
        [".bmp"] = FileCategory.Image,
        [".tiff"] = FileCategory.Image,
        [".tif"] = FileCategory.Image,

        // Archivos comprimidos
        [".zip"] = FileCategory.Archive,
        [".7z"] = FileCategory.Archive,
        [".rar"] = FileCategory.Archive,

        // Office (OOXML)
        [".docx"] = FileCategory.Office,
        [".xlsx"] = FileCategory.Office,
        [".pptx"] = FileCategory.Office
    };

    private readonly IValidationService _validationService;

    public FileCategorizationService(IValidationService validationService)
    {
        _validationService = validationService;
    }

    /// <inheritdoc />
    public async Task<FileCategory> CategorizeAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("El archivo no existe.", filePath);
        }

        // Paso 1: Detectar por extensión
        var extension = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(extension) || !ExtensionMap.TryGetValue(extension, out var category))
        {
            return FileCategory.Unknown;
        }

        // Paso 2: Confirmar con magic bytes
        var headersValid = await _validationService.ValidateHeadersAsync(filePath, category, cancellationToken);

        // Si la extensión dice una cosa pero los magic bytes otra, 
        // reportamos Unknown para seguridad
        return headersValid ? category : FileCategory.Unknown;
    }

    /// <inheritdoc />
    public bool IsCategorySupported(FileCategory category)
    {
        return category != FileCategory.Unknown;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetSupportedExtensions(FileCategory category)
    {
        return ExtensionMap
            .Where(kvp => kvp.Value == category)
            .Select(kvp => kvp.Key)
            .ToList()
            .AsReadOnly();
    }
}
