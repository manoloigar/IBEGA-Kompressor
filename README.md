# IBEGA Kompressor

Aplicación Windows **100% local** para comprimir archivos: sin cuentas, sin nube, sin telemetría.

Flujo de producto: **soltar → comprimir fuerte → (opcional) cifrar → guardar aparte**. Los originales nunca se modifican.

## Qué hace hoy

- **JPEG** y **PNG** se recomprimen con los códecs de Windows.
- **BMP** y **TIFF** se entregan como PNG (sin tocar el original).
- **WebP** se entrega como JPEG con la potencia elegida.
- **PDF** clásico: streams sin filtro → Flate; imágenes JPEG embebidas → se recomprimen. Si no hay ahorro, se descarta.
- **Office (DOCX/XLSX/PPTX)** se recomprime el paquete OOXML.
- Carpetas y lotes salen en un contenedor **`.ibk`**: tar + **Zstandard**, con **AES-256-GCM** si pones clave.
- Ajustes locales: destino, potencia por defecto y abrir carpeta al terminar.
- ZIP sigue en el código como formato de compatibilidad; el producto usa IBK.
- Validación SHA-256 del resultado y archivos temporales aislados.

## Stack

- .NET 10 + WinUI 3 / Windows App SDK
- MVVM (CommunityToolkit.Mvvm)
- ZstdSharp + `System.Formats.Tar` + AES-GCM
- xUnit

## Principios

- Procesamiento local: los archivos no salen de la máquina
- Nunca sobrescribe originales
- Cifrado opcional en el mismo botón de comprimir (la clave no se guarda)
- Extraer `.ibk` (con la misma clave si está protegido) y abrir la carpeta de destino

## Desarrollo

```bash
dotnet build
dotnet test
dotnet run --project src/IBEGA.Kompressor.App
```

## Licencia

Privado — © IBEGA Development
