# IBEGA Kompressor

**Aplicación Windows independiente para compresión local de archivos.**

Rápida, intuitiva y confiable. Sin cuentas, sin nube, sin telemetría.

## Stack Tecnológico

- .NET 10 (LTS)
- WinUI 3 / Windows App SDK
- MVVM con CommunityToolkit.Mvvm
- xUnit para pruebas

## Principios

- 🔒 **Procesamiento 100% local** — tus archivos nunca salen de tu computadora
- 🛡️ **Nunca sobrescribe originales** — los archivos comprimidos se guardan por separado
- ✅ **Validación de cada operación** — hash SHA-256 y verificación de integridad
- 🧩 **Arquitectura modular** — soporte para PDF, imágenes, ZIP y Office

## Estructura

```
src/
  IBEGA.Kompressor.App/          # WinUI 3 UI
  IBEGA.Kompressor.Core/         # Lógica de negocio
  IBEGA.Kompressor.Infrastructure/ # Servicios de plataforma
tests/
  IBEGA.Kompressor.Tests/        # Pruebas unitarias (xUnit)
```

## Desarrollo

```bash
dotnet build
dotnet test
dotnet run --project src/IBEGA.Kompressor.App
```

## Licencia

Privado — © IBEGA Development
