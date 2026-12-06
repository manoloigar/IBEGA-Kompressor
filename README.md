# IBEGA Kompressor

![IBEGA Kompressor](kompressor.svg)

A standalone Windows app for compressing files on your own computer. No accounts, no cloud upload, no telemetry. Originals are left untouched; results are written next to them (or to a folder you choose).

**Product flow:** drop files → compress → optionally encrypt → save separately.

## What's on the default branch

The default branch is `feature/initial-compression-engine` (there is no `main`). On 6 Dec 2026 [PR #1](https://github.com/manoloigar/IBEGA-Kompressor/pull/1) and then [PR #14](https://github.com/manoloigar/IBEGA-Kompressor/pull/14) were merged into it (merge commits `958865c15df7c34f43ef2f5506c016c6077f2c0b` and `7d1e871d93178aba747af473813814ee44ebfcc1`). The branch is now version **1.0.1** plus the optional Grok advisor. This repository is **public**.

PRs #2–#13 (IBK hardening, PDF, images, Explorer verb, signing, parallelism) had already landed on the PR #1 branch, most recently on 28 Nov 2026, 8:06 a.m. America/Mexico_City.

The default branch includes:

- **JPEG** and **PNG** recompressed with Windows codecs; **BMP** and **TIFF** delivered as PNG; **WebP** delivered as JPEG at the selected strength
- **PDF**: unfiltered streams → Flate; embedded JPEGs recompressed; no-savings results are discarded; encrypted PDFs are reported as no improvement
- **Office (DOCX/XLSX/PPTX)** OOXML recompression
- Folders and batches go into an **`.ibk`** container: tar + **Zstandard**, with optional **AES-256-GCM** when a password is provided (the password is not stored)
- Extract `.ibk` (same password if protected) and open the destination folder
- SHA-256 validation and isolated temp files
- Local settings: output folder, default strength, open folder when done
- Estimated and actual space saved; batch work in parallel (capped), with cancellation
- Explorer context menu **Comprimir con Kompressor** (registered by the installer)
- ZIP remains in the code as a compatibility format; the product path uses IBK
- Inno Setup installer script (`installer/ibega-kompressor.iss`) and `tools/pack.ps1`

## Stack

| Part | Path | Stack |
| --- | --- | --- |
| UI | `src/IBEGA.Kompressor.App` | .NET 10 (`net10.0-windows10.0.22621.0`), WinUI 3 / Windows App SDK 1.6, CommunityToolkit.Mvvm, unpackaged (`WindowsPackageType` = None), self-contained, **x64** / `win-x64` |
| Domain | `src/IBEGA.Kompressor.Core` | .NET 10 class library |
| Engines | `src/IBEGA.Kompressor.Infrastructure` | Platform services: JPEG, Office, ZIP, passthrough, PNG/BMP/TIFF/WebP, PDF (PDFsharp), IBK (ZstdSharp.Port, `System.Formats.Tar`, AES-GCM) |
| Tests | `tests/IBEGA.Kompressor.Tests` | xUnit, Moq |
| Installer | `installer/`, `tools/pack.ps1` | Inno Setup 6, per-user unpackaged setup; optional Authenticode signing if a `CN=IBEGA Development` certificate is in the Current User store |

Minimum Windows version in the project file: 10.0.17763. Target: 10.0.22621. CI (`.github/workflows/ci.yml`) builds and tests on `windows-latest` with .NET 10.

## Built with

Built by Manolo Garcia (IBEGA Development) with AI-assisted development in Cursor and Grok. Compression itself always runs on the local machine. An **optional** Grok advisor, merged in [PR #14](https://github.com/manoloigar/IBEGA-Kompressor/pull/14), can call the xAI API to recommend compression power (see [Grok integration](#grok-integration)).

Git history from November 2026 shows substantial work via **Cursor** (Cursor Agent pull requests #1–#13). PR #14 adds the xAI client.

## Grok integration

[PR #14](https://github.com/manoloigar/IBEGA-Kompressor/pull/14) (`cursor/grok-compression-advisor-fa92`, merged into `feature/initial-compression-engine` on 6 Dec 2026, merge commit `7d1e871d93178aba747af473813814ee44ebfcc1`) adds an optional xAI Grok **compression advisor**. CI (`build-and-test` on `windows-latest`) was green on the PR head before the merge. Grok does not perform the compression; it only advises on power and can summarize savings.

When an xAI API key is present, the app calls `POST https://api.x.ai/v1/chat/completions` (default model id `grok-4.7`, configurable in Settings) to recommend the compression power for a batch. The request sends only file extensions, counts, and total bytes — **never file contents**. After a successful run, it adds one sentence summarizing savings.

If the request times out (20 seconds), returns an HTTP error, or yields invalid JSON, the app falls back to local defaults. Files are still compressed locally.

The key is read in this order: the `XAI_API_KEY` environment variable, then Windows Credential Manager (`IBEGA.Kompressor/XAI_API_KEY`), then a DPAPI-protected file at `%LocalAppData%\IBEGA-Kompressor\xai-key.bin`. It is never written to `settings.json` and never logged. Without a key, nothing is sent to xAI; Grok controls are disabled and a hint is shown.

Tests cover this with a mocked client: `GrokAdvisorTests`, `XaiGrokChatClientTests`, `WindowsGrokApiKeyStoreTests`, and `SettingsServiceTests`.

## Screenshots

The product logo is in the repository (`kompressor.svg`, `Ibega dev Kompressor.png`). UI screenshots are not in the repository yet. When they are added under `docs/screenshots/`, uncomment the images below.

<!-- Main window with files dropped and the compress action. Save as docs/screenshots/main.png -->
<!-- ![Main window](docs/screenshots/main.png) -->

<!-- A finished job showing original vs compressed size and savings. Save as docs/screenshots/result.png -->
<!-- ![Compression result](docs/screenshots/result.png) -->

<!-- Settings (output folder, strength). Save as docs/screenshots/settings.png -->
<!-- ![Settings](docs/screenshots/settings.png) -->

<!-- Settings showing the Grok advisor / API key hint (enabled with a key, disabled without one). Save as docs/screenshots/grok-advisor.png -->
<!-- ![Grok compression advisor](docs/screenshots/grok-advisor.png) -->

<!-- Explorer context menu "Comprimir con Kompressor". Save as docs/screenshots/explorer.png -->
<!-- ![Explorer verb](docs/screenshots/explorer.png) -->

## Setup

Prerequisites: Windows 10/11, the .NET 10 SDK, and (for the UI) Windows App SDK workloads. Build as **x64**, not AnyCPU.

### Build and test (1.0.1, default branch)

```bash
dotnet build src/IBEGA.Kompressor.App/IBEGA.Kompressor.App.csproj -p:Platform=x64
dotnet test -p:Platform=x64
```

`dotnet run` sometimes builds the WinUI process without leaving it running. In that case start the built executable:

```powershell
& "src\IBEGA.Kompressor.App\bin\x64\Debug\net10.0-windows10.0.22621.0\win-x64\IBEGA.Kompressor.App.exe"
```

Startup logs, if the window does not open: `%TEMP%\IBEGA-Kompressor-startup.log` and `%LocalAppData%\IBEGA-Kompressor\startup.log`.

### Installer (not a GitHub Release)

There are **no GitHub Releases** and no published setup binary in the repository. You can build one locally, with Inno Setup 6 (`ISCC.exe`) installed:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack.ps1
```

The script writes `artifacts\installer\IBEGA-Kompressor-Setup-1.0.1.exe`. That setup installs per-user to `%LocalAppData%\IBEGA Development\IBEGA Kompressor`, adds a Start Menu shortcut, and associates `.ibk`. It is unpackaged (not MSIX).

## License

© IBEGA Development 2026. The source is public; no SPDX license file is declared yet, and the project remains proprietary unless a license is added. Third-party notices are in `LICENSES.md`.

## Repository status

- GitHub: https://github.com/manoloigar/IBEGA-Kompressor (**public**)
- Description: "IBEGA Kompressor - Aplicación Windows de compresión local de archivos"
- Default branch: `feature/initial-compression-engine` (no `main`), currently at merge commit `7d1e871d93178aba747af473813814ee44ebfcc1` (PR #14)
- PR #1 merged 6 Dec 2026, 11:37 a.m. America/Mexico_City (`958865c15df7c34f43ef2f5506c016c6077f2c0b`): version 1.0.1 and the November feature work
- PR #14 merged 6 Dec 2026, 11:40 a.m. America/Mexico_City (`7d1e871d93178aba747af473813814ee44ebfcc1`): optional xAI Grok compression advisor
- Head branches `cursor/product-spine-foundation-a01f` and `cursor/grok-compression-advisor-fa92` were left in place
- Remote: `https://github.com/manoloigar/IBEGA-Kompressor.git`
