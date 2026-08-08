using Microsoft.Extensions.DependencyInjection;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.Core.ViewModels;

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

        // Servicio de compresión passthrough (fallback)
        services.AddSingleton<ICompressionService, Services.PassthroughCompressionService>();

        // Orquestador como singleton (usa los servicios inyectados)
        services.AddSingleton<ICompressionOrchestrator>(sp =>
            new Services.CompressionOrchestrator(
                sp.GetRequiredService<IFileCategorizationService>(),
                sp.GetRequiredService<IValidationService>(),
                sp.GetRequiredService<ITempFileManager>(),
                sp.GetServices<ICompressionService>(),
                sp.GetRequiredService<ICompressionService>()));

        // ViewModels como transient (cada vista obtiene su propia instancia)
        services.AddTransient<MainViewModel>();

        return services;
    }
}
