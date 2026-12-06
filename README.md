# IBEGA Kompressor

Aplicación Windows para comprimir archivos en el equipo: sin cuentas y sin telemetría. Los archivos no se suben. Grok es opcional; sin clave de xAI no hay ninguna llamada de red.

Flujo de producto: **soltar → comprimir fuerte → (opcional) cifrar → guardar aparte**. Los originales nunca se modifican.

## Qué hace hoy

- **JPEG** y **PNG** se recomprimen con los códecs de Windows.
- **BMP** y **TIFF** se entregan como PNG (sin tocar el original).
- **WebP** se entrega como JPEG con la potencia elegida.
- **PDF** clásico: streams sin filtro → Flate; imágenes JPEG embebidas → se recomprimen. Si no hay ahorro, se descarta.
- **Office (DOCX/XLSX/PPTX)** se recomprime el paquete OOXML.
- Carpetas y lotes salen en un contenedor **`.ibk`**: tar + **Zstandard**, con **AES-256-GCM** si pones clave.
- Ajustes locales: destino, potencia por defecto y abrir carpeta al terminar.
- **Grok (opcional)**: propone la potencia del lote y puede resumir el ahorro. Sin clave, no se usa.
- ZIP sigue en el código como formato de compatibilidad; el producto usa IBK.
- Validación SHA-256 del resultado y archivos temporales aislados.

## Stack

- .NET 10 + WinUI 3 / Windows App SDK
- MVVM (CommunityToolkit.Mvvm)
- ZstdSharp + `System.Formats.Tar` + AES-GCM
- xUnit

## Principios

- Procesamiento local: los archivos no salen de la máquina. Grok, si está activado, solo recibe tipos y tamaños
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

## Grok (opcional)

Sin una clave de xAI, Kompressor no llama a la red y comprime igual que siempre. En Ajustes, los controles de Grok quedan desactivados y se muestra un aviso corto. La compresión, la cola y el cifrado no cambian.

Con clave, y si no apagas las opciones, Grok puede:

1. **Proponer la potencia** (Rápida, Equilibrada o Máxima) al añadir un lote, según los tipos de archivo y sus tamaños.
2. **Resumir el ahorro** al terminar, en una frase junto al resumen numérico.

Si la llamada agota el tiempo (20 s), responde con error HTTP o devuelve JSON inválido, se mantiene la potencia local y el resumen numérico de siempre.

La petición es `POST https://api.x.ai/v1/chat/completions` (compatible con OpenAI). El modelo por defecto es `grok-4.7`. En Ajustes puedes poner otro id: letras, dígitos, punto, guion bajo y guion, hasta 64 caracteres. Un id vacío o con otros caracteres vuelve a `grok-4.7`.

### Cómo poner la clave

Se usa la primera que exista:

1. Variable de entorno `XAI_API_KEY`.
2. Administrador de credenciales de Windows, destino `IBEGA.Kompressor/XAI_API_KEY`.
3. Archivo cifrado con DPAPI en `%LocalAppData%\IBEGA-Kompressor\xai-key.bin`.

En Ajustes, «Guardar clave» escribe en el Administrador de credenciales y, además, el archivo DPAPI. «Quitar clave guardada» borra esas dos copias; no puede borrar la variable de entorno.

La clave no se escribe en `settings.json`, no se muestra en pantalla y no se escribe en los logs. No la pongas en el repositorio ni en un ajuste versionado.

### Qué datos se envían

Solo agregados, nunca el contenido de los archivos:

- extensión (por ejemplo `.jpg` o `.pdf`)
- cuántos archivos hay de ese tipo
- bytes totales de ese tipo
- en el resumen: bytes originales, bytes comprimidos y la potencia usada

No se envían nombres, rutas, bytes de los archivos ni la contraseña AES. La clave de la API va únicamente en la cabecera `Authorization` hacia `api.x.ai`.

## Instalador

Publica Release x64 e Inno Setup (unpackaged, por usuario, sin MSIX):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack.ps1
```

El setup queda en `artifacts\installer\IBEGA-Kompressor-Setup-1.0.1.exe`. Instala en `%LocalAppData%\IBEGA Development\IBEGA Kompressor`, crea el acceso en Inicio y asocia `.ibk`. Hace falta Inno Setup 6 (`ISCC.exe`).

## Licencia

Privado — © IBEGA Development
