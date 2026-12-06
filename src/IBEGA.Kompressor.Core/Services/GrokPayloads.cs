using System.Text.Json;
using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services;

internal static class GrokPayloads
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Profile(IReadOnlyList<GrokFileTypeStat> fileTypes)
        => JsonSerializer.Serialize(new ProfilePayload(fileTypes), Json);

    public static string Savings(GrokSavingsFacts facts)
        => JsonSerializer.Serialize(
            new SavingsPayload(
                facts.Power.ToString(),
                facts.OriginalBytes,
                facts.CompressedBytes,
                facts.OriginalBytes - facts.CompressedBytes,
                facts.FileTypes),
            Json);

    private sealed record ProfilePayload(IReadOnlyList<GrokFileTypeStat> FileTypes);

    private sealed record SavingsPayload(
        string Power,
        long OriginalBytes,
        long CompressedBytes,
        long SavedBytes,
        IReadOnlyList<GrokFileTypeStat> FileTypes);
}
