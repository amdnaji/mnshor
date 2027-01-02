<div align="center">

<img src="src/Mnshor.UI/wwwroot/favicon.svg" alt="Mnshor Logo" width="84" height="84" />

# Mnshor | مَنشُور

### 🔒 100% Private · ⚡ 100% Local in Your Browser · 🌍 Offline PWA

**Your files never leave your device. Zero cloud uploads. Zero servers. Works completely offline.**

[![CI](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml)
[![Deploy](https://github.com/amdnaji/mnshor/actions/workflows/release.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/release.yml)
[![Version](https://img.shields.io/badge/Version-0.11.0--alpha-D4A359)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 11.0 WASM](https://img.shields.io/badge/.NET%2011.0-Blazor%20WASM-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![.NET 11.0 MAUI](https://img.shields.io/badge/.NET%2011.0-MAUI%20Android-3DDC84?logo=android)](src/Mnshor.Maui)

**[Live App (mnshor.ai)](https://mnshor.ai)** · **[English](README.md)** · **[العربية (Arabic)](README.ar.md)**

<br />

<img src="assets/mnshor-preview.png" alt="Mnshor: 100% Private, Local & Offline PDF and Document Suite" width="860" />

</div>

---

> [!IMPORTANT]
> **Verifiable Zero-Upload Privacy:** Open **DevTools -> Network** (or turn on **Airplane Mode** after your first visit) and process any file. **Zero bytes are sent to any server.** Everything runs **100% locally in your browser's RAM** via WebAssembly.

## Why Mnshor?

| | Cloud PDF Sites | **Mnshor (Local WebAssembly)** |
| :--- | :--- | :--- |
| **Processing** | Uploaded to remote servers | **100% in your browser RAM (works offline)** |
| **Privacy** | Trust-based deletion promises | **Verifiable zero-upload** |
| **Speed & Limits** | Upload waits, paywalls, watermarks | **Instant, free, MIT open-source, no sign-up** |
| **Arabic & RTL** | Often broken shaping or reversed BiDi | **First-class Arabic RTL (`HarfBuzz` + BiDi)** |
| **Platforms** | Requires internet | **Windows, macOS, Linux, iOS (PWA) + Native Android (.NET MAUI)** |

---

## Core Tools

- **PDF to Word (`.docx`) / HTML / TXT + Local OCR & AI Vision:** Editable paragraphs, tables, multi-card grids, Arabic RTL BiDi, self-hosted **PaddleOCR v5 ONNX** (WebGPU/WASM + auto-orientation) with **Tesseract.js** fallback, plus optional **AI Vision** (Local LLM / BYOK).
- **Office & Markdown to PDF:** Convert **Word (`.docx`)**, **Excel (`.xlsx`)**, **Markdown (`.md`)**, and **PowerPoint (`.pptx`)** to print-ready PDF, plus **PDF to PowerPoint (`.pptx`)**.
- **PDF to Images & Images to PDF:** Export pages or extract embedded images (`JPG` / `PNG` / `WebP` up to 300 DPI), or combine images into PDF with EXIF auto-fix.
- **Edit & Organize PDF:** Merge, Split/Burst (`.zip`), Rotate, Remove, Reorder/Reverse, Add Page Numbers (including Arabic-Indic `١، ٢، ٣`), Watermark (text/logo/mosaic), and Sign (type, draw, or stamp).
- **Optimize & Secure PDF:** High-quality **Compress PDF** (4 modes, transparency preserved), **Protect & Unlock PDF** (`AES-256` / `AES-128`), and one-click **Metadata & Privacy Sanitizer**.

---

## Native Android App (.NET MAUI)

`src/Mnshor.Maui` is a **100% native Android app** built with .NET 11 MAUI (XAML/C#, zero WebView) sharing the same `Mnshor.Core` PDF engine:

- **Hardware-Accelerated PDF Viewer:** Custom native Android `Canvas` + `PdfRenderer` + `OverScroller` view with continuous vertical scroll, focal-point two-finger pinch-to-zoom (up to 350%), double-tap zoom, jump-to-page, and edge-to-edge Fullscreen mode.
- **Sign PDF:** Smooth finger/stylus drawing pad and typed Arabic/English signatures (`SkiaSharp` + `HarfBuzz`), draggable placement with size slider, delete badge, and **Current Page / All Pages** signing scope.
- **Split & Merge PDF:** Visual page thumbnail grid with range extraction or ZIP burst, plus multi-file PDF merging with reordering.
- **Material Design 3 & Shared Workspace:** Brand-matched **Parchment Light** and **Espresso Dark** themes, instant Arabic RTL / English LTR switching on every page via a shared top title bar, active document hand-off across tabs, unified `⋮` tools menu, Android **Open with Mnshor** (`IntentFilter`), and native Share Sheet export.

---

## Quick Start

Requires **[.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)** and the `wasm-tools` workload (`dotnet workload install wasm-tools`).

```powershell
git clone https://github.com/amdnaji/mnshor.git
cd mnshor

# Run locally
dotnet run --project src/Mnshor/Mnshor.csproj

# Run tests
dotnet test tests/Mnshor.Tests/Mnshor.Tests.csproj -c Release

# Publish static PWA bundle
dotnet publish src/Mnshor/Mnshor.csproj -c Release -o dist/wasm-publish

# Build & publish native Android APK (.NET MAUI, requires android workload)
dotnet publish src/Mnshor.Maui/Mnshor.Maui.csproj -f net11.0-android -c Release -r android-arm64 -p:AndroidPackageFormat=apk
```

---

## Powered By Open Source

[.NET 11 Blazor WASM](https://github.com/dotnet/aspnetcore) · [PDFsharp](https://github.com/empira/PDFsharp) · [PdfPig](https://github.com/UglyToad/PdfPig) · [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) & [ONNX Runtime Web](https://github.com/microsoft/onnxruntime) · [Tesseract.js](https://github.com/naptha/tesseract.js) · [SkiaSharp & HarfBuzz](https://github.com/mono/SkiaSharp) · [Open-XML-SDK](https://github.com/dotnet/Open-XML-SDK) · [OfficeIMO](https://github.com/EvotecIT/OfficeIMO) · [PDF.js](https://github.com/mozilla/pdf.js)

---

## Contributing & License

Contributions and issues are welcome. Fork, create a feature branch, run `dotnet test Mnshor.sln -c Release`, and open a Pull Request.

Licensed under the **[MIT License](LICENSE)**.
