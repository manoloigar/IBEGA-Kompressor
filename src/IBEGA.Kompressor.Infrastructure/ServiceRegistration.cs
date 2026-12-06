using Microsoft.Extensions.DependencyInjection;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure;

/// <summary>
/// Extensiones de registro de servicios para DI.
/// Centraliza toda la configuración del contenedor de inyección de dependencias.
/// </summary>
public static class ServiceRegistration
{
    /// <summary>
    /// Registra todos los servicios de IBEGA Kompressor en el contenedor DI.
    /// </summary>
    public static IServiceCollection AddIBEGAKompressor(this IServiceCollection services)
    {
        services.AddSingleton<ITempFileManager, Services.TempFileManager>();
        services.AddSingleton<IValidationService, Services.ValidationService>();
        services.AddSingleton<IFileCategorizationService, Services.FileCategorizationService>();
        services.AddSingleton<ISettingsService, Services.SettingsService>();
        services.AddSingleton<IGrokApiKeyStore, Services.WindowsGrokApiKeyStore>();
        services.AddSingleton<IGrokChatClient, Services.XaiGrokChatClient>();
        services.AddSingleton<IGrokAdvisor, GrokAdvisor>();

        services.AddSingleton<ICompressionService, Services.JpegCompressionService>();
        services.AddSingleton<ICompressionService, Services.PngCompressionService>();
        services.AddSingleton<ICompressionService, Services.BmpCompressionService>();
        services.AddSingleton<ICompressionService, Services.TiffCompressionService>();
        services.AddSingleton<ICompressionService, Services.WebpCompressionService>();
        services.AddSingleton<ICompressionService, Services.PdfCompressionService>();
        services.AddSingleton<ICompressionService, Services.OfficeCompressionService>();
        services.AddSingleton<Services.IbkContainerCompressionService>();
        services.AddSingleton<ICompressionService>(sp => sp.GetRequiredService<Services.IbkContainerCompressionService>());
        services.AddSingleton<IArchiveContainerService>(sp => sp.GetRequiredService<Services.IbkContainerCompressionService>());

        services.AddSingleton<ICompressionOrchestrator>(sp =>
            new Services.CompressionOrchestrator(
                sp.GetRequiredService<IFileCategorizationService>(),
                sp.GetRequiredService<IValidationService>(),
                sp.GetRequiredService<ITempFileManager>(),
                sp.GetServices<ICompressionService>(),
                sp.GetRequiredService<Services.IbkContainerCompressionService>()));

        return services;
    }
}
