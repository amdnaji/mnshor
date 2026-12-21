using System.Reflection;
using Microsoft.AspNetCore.Components.WebAssembly.Services;

namespace Mnshor.Services;

/// <summary>
/// Downloads heavy Office processing assemblies (OpenXML, OfficeIMO) on demand only when the user
/// navigates to Word, Excel/Markdown, or PowerPoint routes.
/// </summary>
public sealed class WasmLazyModuleLoader : ILazyModuleLoader
{
    private readonly LazyAssemblyLoader _assemblyLoader;
    private bool _openXmlLoaded;
    private bool _officeImoLoaded;
    private bool _pdfPigLoaded;

    public WasmLazyModuleLoader(LazyAssemblyLoader assemblyLoader)
    {
        _assemblyLoader = assemblyLoader;
    }

    public async Task<IEnumerable<Assembly>> LoadAssembliesForRouteAsync(string routePath)
    {
        var assembliesToLoad = new List<string>();

        switch (routePath)
        {
            case "word-to-pdf":
            case "excel-markdown-to-pdf":
            case "excel-to-pdf":
            case "markdown-to-pdf":
                if (!_openXmlLoaded)
                {
                    assembliesToLoad.Add("DocumentFormat.OpenXml.Framework.wasm");
                    assembliesToLoad.Add("DocumentFormat.OpenXml.wasm");
                    _openXmlLoaded = true;
                }
                break;

            case "pdf-to-word":
            case "pdf-to-docx":
            case "pdf-to-html":
            case "pdf-to-txt":
                if (!_openXmlLoaded)
                {
                    assembliesToLoad.Add("DocumentFormat.OpenXml.Framework.wasm");
                    assembliesToLoad.Add("DocumentFormat.OpenXml.wasm");
                    _openXmlLoaded = true;
                }
                if (!_pdfPigLoaded)
                {
                    assembliesToLoad.Add("UglyToad.PdfPig.Core.wasm");
                    assembliesToLoad.Add("UglyToad.PdfPig.Tokens.wasm");
                    assembliesToLoad.Add("UglyToad.PdfPig.Tokenization.wasm");
                    assembliesToLoad.Add("UglyToad.PdfPig.Package.wasm");
                    assembliesToLoad.Add("UglyToad.PdfPig.Fonts.wasm");
                    assembliesToLoad.Add("UglyToad.PdfPig.wasm");
                    _pdfPigLoaded = true;
                }
                break;

            case "powerpoint-pdf":
            case "pptx-to-pdf":
            case "pdf-to-pptx":
                if (!_openXmlLoaded)
                {
                    assembliesToLoad.Add("DocumentFormat.OpenXml.Framework.wasm");
                    assembliesToLoad.Add("DocumentFormat.OpenXml.wasm");
                    _openXmlLoaded = true;
                }
                if (!_officeImoLoaded)
                {
                    assembliesToLoad.Add("OfficeIMO.PowerPoint.wasm");
                    assembliesToLoad.Add("OfficeIMO.PowerPoint.Pdf.wasm");
                    _officeImoLoaded = true;
                }
                break;
        }

        if (assembliesToLoad.Count == 0)
            return Array.Empty<Assembly>();

        try
        {
            return await _assemblyLoader.LoadAssembliesAsync(assembliesToLoad);
        }
        catch
        {
            return Array.Empty<Assembly>();
        }
    }
}
