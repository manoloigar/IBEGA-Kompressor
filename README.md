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
dotnet build src/IBEGA.Kompressor.App/IBEGA.Kompressor.App.csproj -p:Platform=x64
dotnet test -p:Platform=x64
```

`dotnet run` a veces solo compila y no deja el proceso WinUI. Arranca el `.exe` generado:

```powershell
& "src\IBEGA.Kompressor.App\bin\x64\Debug\net10.0-windows10.0.22621.0\win-x64\IBEGA.Kompressor.App.exe"
```

Si no abre ventana, mira `%TEMP%\IBEGA-Kompressor-startup.log` y `%LocalAppData%\IBEGA-Kompressor\startup.log`.

En un PC con Smart App Control / WDAC el `.exe` unpackaged tiene que ir firmado. El build firma `IBEGA.Kompressor.App.exe` si existe un certificado de code signing `CN=IBEGA Development` en `Cert:\CurrentUser\My`.

WinUI self-contained exige **x64** (no AnyCPU). Si Visual Studio dice Any CPU, cambia la plataforma a x64. En un PC ARM: `-p:Platform=ARM64 -p:RuntimeIdentifier=win-arm64` (esa RID aún no está en el `.csproj`).

## Instalador

Publica Release x64 e Inno Setup (unpackaged, por usuario, sin MSIX):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack.ps1
```

El setup queda en `artifacts\installer\IBEGA-Kompressor-Setup-1.0.0.exe`. Instala en `%LocalAppData%\IBEGA Development\IBEGA Kompressor`, crea el acceso en Inicio y asocia `.ibk`. Hace falta Inno Setup 6 (`ISCC.exe`).

## Licencia

Privado — © IBEGA Development
