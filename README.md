<div align="center">

<img src="src/Mnshor.UI/wwwroot/favicon.svg" alt="Mnshor Logo" width="88" height="88" />

# Mnshor — مَنشُور

### 🔒 100% Private · ⚡ 100% Local in Your Browser · 🌍 Runs on Any Platform

**Your files NEVER leave your device. Zero cloud uploads. Zero servers. Works completely offline.**

[![CI](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml)
[![Deploy to GitHub Pages](https://github.com/amdnaji/mnshor/actions/workflows/release.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/release.yml)
[![Version](https://img.shields.io/badge/Version-0.10.1-D4A359)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 11.0 WASM](https://img.shields.io/badge/.NET%2011.0-Blazor%20WebAssembly-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platforms-Windows%20%7C%20macOS%20%7C%20Linux%20%7C%20iOS%20%7C%20Android-0078D6)](#runs-on-any-platform)
[![Privacy](https://img.shields.io/badge/Privacy-100%25%20Local%20%7C%20Zero%20Uploads%20%7C%20Offline%20PWA-059669)](#why-mnshor)

**[English](README.md)** · **[العربية (Arabic)](README.ar.md)**

<br />

<img src="assets/mnshor-preview.png" alt="Mnshor — 100% Private, Local & Offline PDF and Document Suite" width="900" />

</div>

---

> [!IMPORTANT]
> **🛡️ Verifiable Zero-Upload Privacy — Don't Just Trust Us, Prove It Yourself:**
> Open your browser's **DevTools → Network tab** (or turn on **Airplane Mode** after the first visit) and process any PDF, Word, Excel, PowerPoint, or image file. **Zero bytes are ever sent to any server.** Every operation runs **100% locally in your browser's RAM** via WebAssembly.

## Runs on Any Platform

No `.msi`, no `.exe`, no heavy desktop install — just open Mnshor in any modern browser or install it as an **Offline Progressive Web App (PWA)**:

- **Desktop:** Windows, macOS, Linux (Chrome, Edge, Safari, Firefox)
- **Mobile & Tablet:** iOS (iPhone / iPad Safari) & Android (Chrome / Edge / Firefox)
- **Offline Ready:** Cached locally via Service Worker so it works even with no internet connection
- **Native Mobile Ready:** Architected with shared `Mnshor.Core` + `Mnshor.UI` libraries ready for native **.NET MAUI Blazor Hybrid** Android & iOS apps

---

## Why Mnshor? (Mnshor vs. Cloud PDF Sites)

| Feature | Cloud PDF Sites (iLovePDF, Smallpdf, etc.) | **Mnshor (100% Local WebAssembly)** |
| :--- | :--- | :--- |
| **Where Files Are Processed** | Uploaded to remote third-party servers | **100% locally inside your own browser RAM** |
| **Privacy Guarantee** | Trust-based ("we promise to delete later") | **Verifiable zero-upload** (works in Airplane Mode) |
| **Upload / Download Wait** | Slow on large files; limited by internet speed | **Instant** — reads directly from local device memory |
| **File Limits & Paywalls** | Daily task limits, size caps, watermarks | **Free, open-source (MIT), no watermarks, no sign-up** |
| **Platform Support** | Requires active internet connection | **Windows, macOS, Linux, iOS, Android + Offline PWA** |

### Core Engineering Highlights
- **100% In-Memory & Zero Cloud Uploads**: Sensitive legal, financial, medical, and enterprise documents never leave your device.
- **First-Class Arabic (RTL) & Complex Script Shaping**: Powered by `SkiaSharp.HarfBuzz` compiled to WebAssembly with bundled open-source Arabic (`IBM Plex Sans Arabic`, `Amiri`) and signature script fonts loaded lazily on demand.
- **Bilingual Experience (Arabic & English)**: Instant one-click switch between Arabic (`RTL`) and English (`LTR`) interfaces.
- **Live Upload & Processing Progress**: Smooth chunked in-memory file loading progress bars across all tools, plus execution telemetry in milliseconds (`ms`).
- **Lean Initial Boot**: Heavy Office assemblies (`DocumentFormat.OpenXml`, `OfficeIMO`) and fonts load lazily only when you open tools that need them.

---

## Included Tools & Capabilities

| Tool | Description | Key Features |
| :--- | :--- | :--- |
| **1. Merge PDF** | Combine multiple PDF files into a single document in memory. | Drag-and-drop multi-file upload, visual reordering, page count badges, instant merged output. |
| **2. Split & Extract PDF** | Extract custom page ranges or burst a PDF into individual pages. | Custom range syntax (e.g., `1-3, 5, 8-10`) or **Burst Mode** (packages every page as an individual PDF inside an in-memory `.zip` archive). |
| **3. Rotate PDF Pages** | Rotate all or specific PDF pages by `90° CW`, `90° CCW`, or `180°`. | Live page thumbnail previews, individual page rotation, odd/even/custom range batch rotation, 100+ page pagination. |
| **4. Remove PDF Pages** | Delete unwanted pages visually or by range expression. | Click-to-remove visual cards, select odd/even/invert, safeguard preventing empty documents. |
| **5. Reorder & Reverse PDF** | Rearrange page sequence visually or via custom order syntax. | Move first/last/up/down, jump-to-position, one-click **Reverse Order (`N..1`)**, or custom sequence (`3, 1, 2, 4-6`). |
| **6. Metadata & Privacy Sanitizer** | Inspect, edit, or completely strip hidden PDF metadata. | Edit `Title`, `Author`, `Subject`, `Keywords`, `Creator`, `Producer`, or use **One-Click Privacy Sanitizer** to wipe all hidden properties and XMP streams. |
| **7. Watermark PDF** | Stamp text or image logos across PDF pages with live preview. | Text & image watermarks, Arabic shaping, 9-grid positioning, **Mosaic Tiling**, opacity, custom rotation, Over/Below content layer, page range targeting. |
| **8. Word (`.docx`) ↔ PDF, Excel & Markdown** | Bidirectional conversion between Word (`.docx`) and PDF, plus `.xlsx` and `.md` to print-ready PDFs in RAM. | **PDF → Word (`.docx`)**: Flowing editable mode (headings, paragraphs, tables, images) & Exact Layout frame mode, Arabic `RTL` BiDi reconstruction, and smart scanned-page handling.<br>**Word (`.docx`) → PDF**: Headings, tables, lists, inline styling, images, RTL/LTR.<br>**Excel (`.xlsx`) & Markdown (`.md`)**: Multi-sheet selector, live preview, RTL/LTR column flow, code blocks, and tables. |
| **9. Sign PDF Document** | Sign and stamp PDFs interactively in memory with OS fonts, freehand drawing, or image stamps. | **Type (OS Fonts)** with Arabic & English script fonts and flourish underline, **Draw Freehand** canvas, **Upload Image/Stamp** with ink tinting, interactive drag/drop/resize for **Signature**, **Date**, and **Official Stamp** fields, high-DPI preview up to 500 MB. |
| **10. PowerPoint (`.pptx`) ↔ PDF** | Bidirectional conversion between PowerPoint presentations and PDF 100% in memory using pure-.NET open-source engines. | **PPTX → PDF**: Slide thumbnail inspector with per-slide selection, live upload & conversion progress bars, custom/polygon/hollow shapes (`Hexagon`, `Donut`, `Frame`, arrows, stars, masked images), dark & light themes, speaker notes, slide numbers, compact PDF optimization.<br>**PDF → PPTX**: High-DPI (144 / 216 DPI) page-by-page rendering into valid Microsoft PowerPoint `.pptx` decks with `Match Source`, `16:9`, or `4:3` slide sizing and custom page ranges. |
| **11. PDF to Images (`JPG` / `PNG` / `WebP`)** | Convert PDF pages into high-DPI images or extract all embedded raster images from a PDF 100% in memory. | **Page to Image**: Visual lazy-loaded page thumbnail picker, custom page ranges (`1-3, 5`), `JPG` / `PNG` / `WebP` output, `Normal (150 DPI)` / `High (216 DPI)` / `Ultra (300 DPI)` quality, live progress bar, direct download for single pages or in-memory `.zip` for multi-page exports.<br>**Extract Embedded Images**: Scans `/XObject` streams (including Form XObjects and `/SMask` transparency) at native resolution with preview gallery, one-click single image download, and batch `.zip` export. |
| **12. Images to PDF (`JPG` / `PNG` / `WebP`)** | Convert multiple images (`JPG`, `PNG`, `WebP`, `BMP`, `GIF`) into print-ready PDFs 100% in memory. | Multi-image upload (`+ Add More Images`), visual reorder & sort (`A–Z`, `Z–A`, Reverse), per-image & batch `90°` rotation, automatic EXIF orientation fix, **Page Orientation** (`Portrait`/`Landscape`), **Page Size** (`Fit`/`A4`/`US Letter`), **Margins** (`No margin`/`Small`/`Big`), and **Merge into one PDF** or **Separate PDFs (ZIP)**. |
| **13. Add Page Numbers to PDF** | Stamp customizable, print-ready page numbers across PDF documents 100% in memory. | Live `PDF.js` page thumbnail preview with real-time overlays, 6-spot **Position** grid (Top/Bottom × Left/Center/Right), **CropBox-aware** margins (`Small`/`Recommended`/`Big`), **First page is cover page** toggle, custom starting number & page range (`From`–`To`), format presets (`{n}`, `Page {n}`, `Page {n} of {p}`, `{n} / {p}`, Custom template), **Arabic-Indic numerals (`١، ٢، ٣`)**, and full typography controls (font, size, bold/italic/underline, color, opacity). |
| **14. Compress PDF** | Reduce PDF file size 100% in memory while keeping vector text razor-sharp and preserving transparency. | Single PDF or multi-PDF batch (`.zip`), 4 quality modes (**High Quality**, **Recommended**, **Extreme**, and **Custom** JPEG quality slider + max resolution), `Mitchell` bicubic image optimization, proportional `/SMask` alpha preservation, optional **Grayscale** & metadata/thumbnail stripping, strict never-increase-size guard, and Before vs. After savings card with instant re-compression. |
| **15. Protect & Unlock PDF** | Encrypt PDFs with strong passwords or unlock protected PDFs 100% offline on your device. | **Protect PDF (`/protect`)**: **AES-256 (PDF 2.0)** & **AES-128** encryption, live 4-segment **Password Strength Indicator** with rule chips, confirm-password validation, and show/hide toggle.<br>**Unlock PDF (`/unlock`)**: Auto-detects lock status on upload (password-protected, permissions-locked only, or unlocked), cleanly decrypts both User and Owner password PDFs, and exports a permanently unlocked PDF. |

---

## Architecture

```mermaid
flowchart TB
    Browser["Browser / Offline PWA<br/>(Windows, macOS, Linux, iOS, Android)"] --> WasmHost["src/Mnshor<br/>(Blazor WebAssembly PWA + SkiaSharp/HarfBuzz WASM)"]
    WasmHost --> SharedUI["src/Mnshor.UI<br/>(Shared Razor Class Library: 15 Tool Pages + PDF.js)"]
    WasmHost --> Core["src/Mnshor.Core<br/>(100% In-Memory C# Engines: PDFsharp, SkiaSharp, OpenXML, OfficeIMO)"]
    SharedUI --> Core
    FutureMaui["Future: .NET MAUI Blazor Hybrid<br/>(Native Android & iOS)"] -.reuses 100%.-> SharedUI
    FutureMaui -.reuses 100%.-> Core
```

### Repository Structure

```text
mnshor/
├── Mnshor.sln                                # Solution file (.NET 11)
├── src/
│   ├── Mnshor.Core/                          # Platform-agnostic in-memory PDF, Office, Image, Font & Localization engines
│   ├── Mnshor.UI/                            # Shared Razor Class Library (15 tool pages, layout, Prism CSS, PDF.js)
│   └── Mnshor/                               # Blazor WebAssembly PWA host (index.html, Service Worker, lazy fonts & assemblies)
└── tests/
    └── Mnshor.Tests/                         # xUnit test suite covering all processing engines
```

---

## Getting Started

### Prerequisites

- **[.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)**
- **`.NET wasm-tools` workload** (required to link native `SkiaSharp` & `HarfBuzz` WebAssembly libraries):
  ```powershell
  dotnet workload install wasm-tools
  ```

### 1. Clone & Run in Development Mode

```powershell
git clone https://github.com/amdnaji/mnshor.git
cd mnshor

dotnet run --project src/Mnshor/Mnshor.csproj
```

### 2. Run the Automated Unit Tests

```powershell
dotnet test tests/Mnshor.Tests/Mnshor.Tests.csproj -c Release
```

### 3. Publish Static WebAssembly PWA Bundle

```powershell
dotnet publish src/Mnshor/Mnshor.csproj -c Release -o dist/wasm-publish
```

Deploy the contents of `dist/wasm-publish/wwwroot` to any static host (Cloudflare Pages, GitHub Pages, Netlify, Vercel, or Azure Static Web Apps).

---

## Special Thanks & Open-Source Acknowledgments

**Mnshor** stands on the shoulders of extraordinary open-source projects. We extend our sincere gratitude to the authors, maintainers, and communities behind the libraries that make 100% local, in-memory document processing possible:

| Project | Role in Mnshor | License |
| :--- | :--- | :--- |
| **[.NET 11 & ASP.NET Core Blazor](https://github.com/dotnet/aspnetcore)** | High-performance runtime, Interactive Server UI components, and Windows Service hosting (`Microsoft.Extensions.Hosting.WindowsServices`). | [MIT](https://github.com/dotnet/aspnetcore/blob/main/LICENSE.txt) |
| **[PDFsharp](https://github.com/empira/PDFsharp)** | Core in-memory PDF document reading, page assembly, splitting, rotation, metadata sanitization, and vector drawing. | [MIT](https://github.com/empira/PDFsharp/blob/master/LICENSE) |
| **[PdfPig](https://github.com/UglyToad/PdfPig)** | Pure-.NET PDF glyph coordinate, font, CMap, vector path, and image extraction powering local PDF-to-Word reconstruction. | [Apache-2.0](https://github.com/UglyToad/PdfPig/blob/master/LICENSE) |
| **[Tesseract.js](https://github.com/naptha/tesseract.js)** | Self-hosted WebAssembly LSTM OCR engine enabling 100% offline Arabic and English recognition for scanned PDFs. | [Apache-2.0](https://github.com/naptha/tesseract.js/blob/master/LICENSE.md) |
| **[SkiaSharp](https://github.com/mono/SkiaSharp) & [HarfBuzz](https://github.com/harfbuzz/harfbuzz)** | 2D graphics rendering, image watermark compositing, and complex Arabic (`RTL`) text shaping (`SkiaSharp.HarfBuzz`). | [MIT](https://github.com/mono/SkiaSharp/blob/main/LICENSE.md) |
| **[Open-XML-SDK (`DocumentFormat.OpenXml`)](https://github.com/dotnet/Open-XML-SDK)** | Native in-memory parsing and generation of Microsoft Word (`.docx`), Excel (`.xlsx`), and PowerPoint (`.pptx`) files without requiring Office installation. | [MIT](https://github.com/dotnet/Open-XML-SDK/blob/main/LICENSE) |
| **[OfficeIMO (`OfficeIMO.PowerPoint.Pdf`)](https://github.com/EvotecIT/OfficeIMO)** | Pure-.NET PowerPoint (`.pptx`) to vector PDF export engine (charts, tables, shapes, SmartArt, and slide layouts). | [MIT](https://github.com/EvotecIT/OfficeIMO/blob/master/LICENSE) |
| **[Mozilla PDF.js](https://github.com/mozilla/pdf.js)** | Fast client-side PDF page thumbnail previews inside the browser. | [Apache-2.0](https://github.com/mozilla/pdf.js/blob/master/LICENSE) |
| **[WiX Toolset](https://github.com/wixtoolset/wix)** | Packaging Mnshor and `MnshorService` into a clean Windows `.msi` installer. | [MS-RL](https://wixtoolset.org/about/license/) |
| **[xUnit.net](https://github.com/xunit/xunit) & [Coverlet](https://github.com/coverlet-coverage/coverlet)** | Automated unit testing and code coverage verification for all document engines. | [Apache-2.0](https://github.com/xunit/xunit/blob/main/LICENSE) / [MIT](https://github.com/coverlet-coverage/coverlet/blob/master/LICENSE) |
| **[IBM Plex Sans Arabic](https://github.com/IBM/plex) & [Plus Jakarta Sans](https://github.com/tokotype/PlusJakartaSans)** | Crisp, modern open-source typography for our Arabic and English user interfaces. | [OFL-1.1](https://openfontlicense.org/) |

---

## Contributing

Contributions, bug reports, and feature requests are welcome!

1. Fork the repository.
2. Create a feature branch (`git checkout -b feat/your-feature`).
3. Ensure all unit tests pass (`dotnet test Mnshor.sln -c Release`).
4. Commit your changes and open a Pull Request.

---

## License

This project is open-source software licensed under the **[MIT License](LICENSE)**.
