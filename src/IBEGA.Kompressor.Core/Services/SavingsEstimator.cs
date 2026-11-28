using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Estima el ahorro antes de comprimir, a partir de la extensión y la potencia.
/// No lee el contenido: es una previsión, no el resultado.
/// </summary>
public static class SavingsEstimator
{
    public static int EstimatePercent(IEnumerable<string> paths, CompressionPower power)
    {
        var items = paths as IReadOnlyList<string> ?? paths.ToArray();
        if (items.Count == 0)
        {
            return 0;
        }

        long weighted = 0;
        long weight = 0;
        long unweighted = 0;
        foreach (var path in items)
        {
            var baseline = BaselinePercent(path);
            unweighted += baseline;
            var size = MeasureBytes([path]);
            if (size > 0)
            {
                weighted += baseline * size;
                weight += size;
            }
        }

        var balanced = weight > 0
            ? (int)Math.Round((double)weighted / weight)
            : (int)Math.Round((double)unweighted / items.Count);
        return AdjustForPower(balanced, power);
    }

    public static long MeasureBytes(IEnumerable<string> paths)
    {
        long total = 0;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                if (File.Exists(path))
                {
                    total += new FileInfo(path).Length;
                    continue;
                }

                if (!Directory.Exists(path))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    total += new FileInfo(file).Length;
                }
            }
            catch (IOException)
            {
                // Un archivo bloqueado no anula la estimación del resto.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return total;
    }

    public static int BaselinePercent(string path)
    {
        if (Directory.Exists(path))
        {
            return 16;
        }

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => 18,
            ".png" => 28,
            ".webp" => 12,
            ".bmp" => 70,
            ".tif" or ".tiff" => 45,
            ".pdf" => 22,
            ".docx" or ".xlsx" or ".pptx" => 14,
            ".zip" or ".7z" or ".rar" or ".ibk" => 4,
            _ => 8
        };
    }

    public static int AdjustForPower(int balancedPercent, CompressionPower power)
    {
        var scaled = power switch
        {
            CompressionPower.Fast => balancedPercent * 0.55,
            CompressionPower.Maximum => balancedPercent * 1.35,
            _ => balancedPercent
        };

        return (int)Math.Clamp(Math.Round(scaled), 0, 90);
    }
}
