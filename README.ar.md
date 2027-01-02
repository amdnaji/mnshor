<div dir="rtl" align="center">

<img src="src/Mnshor.UI/wwwroot/favicon.svg" alt="شعار مَنشُور" width="84" height="84" />

# مَنشُور | Mnshor

### 🔒 خصوصية 100% · ⚡ محلي بالكامل في متصفحك · 🌍 يعمل بدون إنترنت (PWA)

**ملفاتك لا تغادر جهازك أبداً. بدون رفع للسحابة. بدون خوادم. يعمل بالكامل بدون إنترنت.**

[![CI](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/ci.yml)
[![Deploy](https://github.com/amdnaji/mnshor/actions/workflows/release.yml/badge.svg)](https://github.com/amdnaji/mnshor/actions/workflows/release.yml)
[![Version](https://img.shields.io/badge/Version-0.11.0--alpha-D4A359)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 11.0 WASM](https://img.shields.io/badge/.NET%2011.0-Blazor%20WASM-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![.NET 11.0 MAUI](https://img.shields.io/badge/.NET%2011.0-MAUI%20Android-3DDC84?logo=android)](src/Mnshor.Maui)

**[التطبيق المباشر (mnshor.ai)](https://mnshor.ai)** · **[English](README.md)** · **[العربية (Arabic)](README.ar.md)**

<br />

<img src="assets/mnshor-preview.png" alt="مَنشُور: محطة معالجة PDF والمستندات المحلية والخاصة 100%" width="860" />

</div>

---

<div dir="rtl">

> [!IMPORTANT]
> **خصوصية يمكنك إثباتها بنفسك:** افتح تبويب **Network** في أدوات المطور بالمتصفح (أو فعّل **وضع الطيران** بعد أول زيارة) وجرّب أي أداة. **لا يُرسل بايت واحد إلى أي خادم خارجي.** كل شيء يعمل **محلياً 100% في ذاكرة متصفحك** عبر WebAssembly.

## لماذا مَنشُور؟

| | المواقع السحابية | **مَنشُور (محلي 100% عبر WebAssembly)** |
| :--- | :--- | :--- |
| **المعالجة** | تُرفع لخوادم خارجية | **100% داخل ذاكرة متصفحك (يعمل بدون إنترنت)** |
| **الخصوصية** | وعود فقط بالحذف لاحقاً | **صفر رفع للسحابة بشكل قابل للتحقق** |
| **السرعة والقيود** | انتظار رفع، اشتراكات، علامات مائية | **فوري، مجاني، مفتوح المصدر (MIT)، بلا تسجيل** |
| **دعم العربية** | تشوّه الحروف أو انعكاس الاتجاه | **دعم عربي RTL أصيل (`HarfBuzz` + BiDi)** |
| **الأنظمة** | يتطلب إنترنت دائماً | **Windows، macOS، Linux، iOS (PWA) + تطبيق أندرويد أصلي (.NET MAUI)** |

---

## الأدوات الأساسية

- **تحويل PDF إلى Word (`.docx`) و HTML و TXT + OCR محلي و AI Vision:** فقرات وجداول وشبكات بطاقات قابلة للتعديل، دعم عربي RTL متقدم، محرك **PaddleOCR v5 ONNX** محلي (WebGPU/WASM + تدوير تلقائي) مع **Tesseract.js** احتياطي، وخيار **AI Vision** (نماذج محلية أو BYOK).
- **تحويل Office و Markdown إلى PDF:** تحويل **Word (`.docx`)**، **Excel (`.xlsx`)**، **Markdown (`.md`)**، و **PowerPoint (`.pptx`)** إلى PDF، بالإضافة لتحويل **PDF إلى PowerPoint (`.pptx`)**.
- **التحويل بين PDF والصور:** تصدير الصفحات أو استخراج الصور المضمنة (`JPG` / `PNG` / `WebP` حتى 300 DPI)، أو دمج الصور في PDF مع تصحيح اتجاه EXIF.
- **تنظيم وتعديل PDF:** دمج، تقسيم وفصل (`.zip`)، تدوير، حذف، إعادة ترتيب/عكس، ترقيم الصفحات (بما فيها الأرقام العربية `١، ٢، ٣`)، علامة مائية (نص/شعار/فسيفساء)، وتوقيع تفاعلي (كتابة أو رسم أو ختم).
- **الضغط والأمان:** **ضغط PDF** (4 أوضاع مع حفظ الشفافية)، **حماية وفك حماية PDF** (`AES-256` / `AES-128`)، و**منظف البيانات الوصفية والخصوصية** بنقرة واحدة.

---

## تطبيق أندرويد الأصلي (.NET MAUI)

مشروع `src/Mnshor.Maui` هو **تطبيق أندرويد أصلي 100%** مبني بـ .NET 11 MAUI (XAML/C# بدون WebView) ويشارك نفس محرك `Mnshor.Core`:

- **عارض PDF أصلي مسرّع بالعتاد (GPU):** مبني مباشرة فوق `Android Canvas` + `PdfRenderer` + `OverScroller` بتمرير عمودي متواصل، تكبير وتصغير بإصبعين (حتى 350%)، نقر مزدوج، قفز مباشر لأي صفحة، ووضع ملء الشاشة.
- **توقيع PDF:** رسم حر بالإصبع أو القلم وتوقيع نصي بخطوط عربية وإنجليزية (`SkiaSharp` + `HarfBuzz`)، سحب مباشر وتغيير الحجم، زر حذف التوقيع، وخيار **الصفحة الحالية أو جميع الصفحات**.
- **تقسيم ودمج PDF:** شبكة مصغرات بصرية لاستخراج صفحات محددة أو فصل الكل إلى `.zip`، ودمج عدة ملفات PDF مع إعادة الترتيب.
- **Material Design 3 ومساحة عمل موحّدة:** ثيمان مستوحيان من الشعار (**كريمي فاتح** و**إسبريسو داكن**)، شريط علوي مشترك في جميع الصفحات لتبديل اللغة (`عربي / EN`) والثيم، مستند نشط مشترك بين التبويبات، قائمة خدمات موحدة (`⋮`)، دعم **فتح بواسطة مَنشُور (`IntentFilter`)**، ومشاركة أصلية عبر نظام أندرويد.

---

## التشغيل السريع من المصدر

يتطلب **[.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)** وحزمة `wasm-tools` (`dotnet workload install wasm-tools`).

</div>

```powershell
git clone https://github.com/amdnaji/mnshor.git
cd mnshor

# التشغيل المحلي
dotnet run --project src/Mnshor/Mnshor.csproj

# تشغيل الاختبارات
dotnet test tests/Mnshor.Tests/Mnshor.Tests.csproj -c Release

# نشر نسخة WebAssembly PWA الثابتة
dotnet publish src/Mnshor/Mnshor.csproj -c Release -o dist/wasm-publish

# بناء ونشر نسخة أندرويد الأصلية (.NET MAUI APK)
dotnet publish src/Mnshor.Maui/Mnshor.Maui.csproj -f net11.0-android -c Release -r android-arm64 -p:AndroidPackageFormat=apk
```

<div dir="rtl">

---

## مبني على تقنيات مفتوحة المصدر

[.NET 11 Blazor WASM](https://github.com/dotnet/aspnetcore) · [PDFsharp](https://github.com/empira/PDFsharp) · [PdfPig](https://github.com/UglyToad/PdfPig) · [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) & [ONNX Runtime Web](https://github.com/microsoft/onnxruntime) · [Tesseract.js](https://github.com/naptha/tesseract.js) · [SkiaSharp & HarfBuzz](https://github.com/mono/SkiaSharp) · [Open-XML-SDK](https://github.com/dotnet/Open-XML-SDK) · [OfficeIMO](https://github.com/EvotecIT/OfficeIMO) · [PDF.js](https://github.com/mozilla/pdf.js)

---

## المساهمة والترخيص

نرحب بالمساهمات وبلاغات الأخطاء. قم بعمل Fork، أنشئ فرعاً لميزتك، تأكد من نجاح `dotnet test Mnshor.sln -c Release`، ثم افتح Pull Request.

مرخّص بموجب **[رخصة MIT](LICENSE)**.

</div>
