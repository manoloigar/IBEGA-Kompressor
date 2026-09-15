using Microsoft.Extensions.DependencyInjection;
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
        // Servicios singleton (una instancia para toda la app)
        services.AddSingleton<ITempFileManager, Services.TempFileManager>();
        services.AddSingleton<IValidationService, Services.ValidationService>();
        services.AddSingleton<IFileCategorizationService, Services.FileCategorizationService>();
        services.AddSingleton<ISettingsService, Services.SettingsService>();

        // Servicios de compresión (se usarán en orden o por categoría)
        services.AddSingleton<ICompressionService, Services.JpegCompressionService>();
        services.AddSingleton<ICompressionService, Services.OfficeCompressionService>();
        services.AddSingleton<ICompressionService, Services.ZipCompressionService>();
        services.AddSingleton<ICompressionService, Services.PassthroughCompressionService>();

        // Orquestador como singleton (usa los servicios inyectados)
        services.AddSingleton<ICompressionOrchestrator>(sp =>
            new Services.CompressionOrchestrator(
                sp.GetRequiredService<IFileCategorizationService>(),
                sp.GetRequiredService<IValidationService>(),
                sp.GetRequiredService<ITempFileManager>(),
                sp.GetServices<ICompressionService>(),
                sp.GetServices<ICompressionService>().First(s => s is Services.ZipCompressionService)));

        return services;
    }
}
