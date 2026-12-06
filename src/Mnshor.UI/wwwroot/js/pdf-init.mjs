import * as pdfjsLib from './pdf.min.mjs';

// Classic scripts (mnshor.js) read this global. pdf.js 4+ ships ESM only.
window.pdfjsLib = pdfjsLib;

const workerUrl = new URL('pdf.worker.min.mjs', import.meta.url).href;
pdfjsLib.GlobalWorkerOptions.workerSrc = workerUrl;

window.mnshor = window.mnshor || {};
window.mnshor.pdfWasmUrl = new URL('pdfjs/wasm/', import.meta.url).href;

// Pre-cache the PDF.js worker script into an in-memory Blob URL so PDF previews
// continue working even if the user switches offline before opening their first PDF
// (including in Development mode where the PWA Service Worker is inactive).
fetch(workerUrl)
    .then(resp => resp.ok ? resp.blob() : null)
    .then(blob => {
        if (blob) {
            const blobUrl = URL.createObjectURL(new Blob([blob], { type: 'text/javascript' }));
            pdfjsLib.GlobalWorkerOptions.workerSrc = blobUrl;
            window.mnshor._pdfWorkerBlobUrl = blobUrl;
        }
    })
    .catch(() => { /* Keep default workerUrl */ });

window.dispatchEvent(new Event('mnshor-pdfjs-ready'));
