window.mnshor = window.mnshor || {};

if (window.pdfjsLib && !window.pdfjsLib.GlobalWorkerOptions.workerSrc) {
    window.pdfjsLib.GlobalWorkerOptions.workerSrc = '_content/Mnshor.UI/js/pdf.worker.min.mjs';
}

window.mnshor._pdfDoc = null;
window.mnshor._pdfLoadingTask = null;
window.mnshor._thumbCache = new Map();
window.mnshor._renderingPages = new Set();
window.mnshor._intersectionObserver = null;
window.mnshor._mutationObserver = null;

window.mnshor.downloadFileFromByteArray = function (fileName, contentType, byteArray) {
    const blob = new Blob([byteArray], { type: contentType });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = fileName ?? 'download';
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    setTimeout(() => URL.revokeObjectURL(url), 60000);
};

window.mnshor.setDocumentDirection = function (direction) {
    document.documentElement.setAttribute('dir', direction);
    document.documentElement.setAttribute('lang', direction === 'rtl' ? 'ar' : 'en');
};

window.mnshor.getInitialLanguage = function () {
    try {
        const saved = localStorage.getItem('mnshor_lang');
        if (saved === 'ar' || saved === 'en') {
            return saved;
        }
    } catch { }

    const langs = (navigator.languages && navigator.languages.length > 0)
        ? navigator.languages
        : [navigator.language || navigator.userLanguage || 'en'];

    for (const l of langs) {
        if (typeof l === 'string' && l.toLowerCase().startsWith('ar')) {
            return 'ar';
        }
        if (typeof l === 'string' && l.toLowerCase().startsWith('en')) {
            return 'en';
        }
    }

    return 'en';
};

window.mnshor.saveLanguage = function (lang) {
    try {
        if (lang === 'ar' || lang === 'en') {
            localStorage.setItem('mnshor_lang', lang);
        }
    } catch { }
};

window.mnshor.toggleFullscreen = function (elementId) {
    const el = document.getElementById(elementId);
    if (!el) return;
    if (!document.fullscreenElement) {
        if (el.requestFullscreen) el.requestFullscreen();
    } else {
        if (document.exitFullscreen) document.exitFullscreen();
    }
};

window.mnshor._promoPdfCache = window.mnshor._promoPdfCache || {};
window.mnshor.renderPromoPdfPage = async function (pdfUrl, canvasId) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;
    if (!window.pdfjsLib) {
        await new Promise((resolve) => {
            const onReady = () => { window.removeEventListener('mnshor-pdfjs-ready', onReady); resolve(); };
            window.addEventListener('mnshor-pdfjs-ready', onReady);
            setTimeout(() => { window.removeEventListener('mnshor-pdfjs-ready', onReady); resolve(); }, 4000);
        });
    }
    if (!window.pdfjsLib) return;
    try {
        if (!window.pdfjsLib.GlobalWorkerOptions.workerSrc || window.pdfjsLib.GlobalWorkerOptions.workerSrc.endsWith('.js')) {
            window.pdfjsLib.GlobalWorkerOptions.workerSrc = '_content/Mnshor.UI/js/pdf.worker.min.mjs';
        }
        let pdf = window.mnshor._promoPdfCache[pdfUrl];
        if (!pdf) {
            const resp = await fetch(pdfUrl);
            if (!resp.ok) throw new Error('HTTP ' + resp.status);
            const buf = await resp.arrayBuffer();
            pdf = await window.pdfjsLib.getDocument({
                data: new Uint8Array(buf),
                wasmUrl: window.mnshor.pdfWasmUrl || '_content/Mnshor.UI/js/pdfjs/wasm/'
            }).promise;
            window.mnshor._promoPdfCache[pdfUrl] = pdf;
        }
        const page = await pdf.getPage(1);
        const baseViewport = page.getViewport({ scale: 1 });
        const targetWidth = canvas.parentElement ? Math.max(240, canvas.parentElement.clientWidth) : 340;
        const scale = (targetWidth / baseViewport.width) * (window.devicePixelRatio || 1.5);
        const viewport = page.getViewport({ scale });
        canvas.width = viewport.width;
        canvas.height = viewport.height;
        const ctx = canvas.getContext('2d');
        await page.render({ canvasContext: ctx, viewport }).promise;
    } catch (e) {
        console.warn('Promo PDF render error:', e);
    }
};

window.mnshor.disposePdfPreview = function () {
    if (window.mnshor._intersectionObserver) {
        window.mnshor._intersectionObserver.disconnect();
        window.mnshor._intersectionObserver = null;
    }
    if (window.mnshor._mutationObserver) {
        window.mnshor._mutationObserver.disconnect();
        window.mnshor._mutationObserver = null;
    }
    const loadingTask = window.mnshor._pdfLoadingTask
        || (window.mnshor._pdfDoc && window.mnshor._pdfDoc.loadingTask)
        || null;
    window.mnshor._pdfLoadingTask = null;
    window.mnshor._pdfDoc = null;
    if (loadingTask && typeof loadingTask.destroy === 'function') {
        loadingTask.destroy().catch(() => { });
    }
    window.mnshor._thumbCache.clear();
    window.mnshor._renderingPages.clear();
};

window.mnshor._applyCachedThumbnail = function (holder, pageNum) {
    if (!window.mnshor._thumbCache.has(pageNum)) return false;
    const dataUrl = window.mnshor._thumbCache.get(pageNum);
    const img = holder.querySelector('img.page-thumbnail-canvas');
    if (img && img.getAttribute('src') !== dataUrl) {
        img.setAttribute('src', dataUrl);
    }
    holder.setAttribute('data-loaded', 'true');
    return true;
};

window.mnshor._renderSinglePage = async function (pageNum) {
    if (!window.mnshor._pdfDoc) return;
    if (window.mnshor._thumbCache.has(pageNum) || window.mnshor._renderingPages.has(pageNum)) {
        return;
    }

    window.mnshor._renderingPages.add(pageNum);
    try {
        const page = await window.mnshor._pdfDoc.getPage(pageNum);
        const baseViewport = page.getViewport({ scale: 1.0 });
        const targetWidth = 185;
        const scale = targetWidth / baseViewport.width;
        const viewport = page.getViewport({ scale: scale });

        const canvas = document.createElement('canvas');
        canvas.width = viewport.width;
        canvas.height = viewport.height;

        const context = canvas.getContext('2d');
        await page.render({
            canvas: canvas,
            canvasContext: context,
            viewport: viewport
        }).promise;

        const dataUrl = canvas.toDataURL('image/jpeg', 0.8);
        window.mnshor._thumbCache.set(pageNum, dataUrl);

        // Update all matching holders currently in the DOM
        const holders = document.querySelectorAll(`.preview-canvas-holder[data-pdf-page="${pageNum}"]`);
        holders.forEach(h => window.mnshor._applyCachedThumbnail(h, pageNum));
    } catch (err) {
        console.warn(`Failed rendering page ${pageNum}:`, err);
    } finally {
        window.mnshor._renderingPages.delete(pageNum);
    }
};

window.mnshor.syncLazyThumbnails = function (containerId) {
    const container = document.getElementById(containerId || 'pdf-thumbnails-grid');
    if (!container) return;

    const holders = container.querySelectorAll('.preview-canvas-holder[data-pdf-page]');
    holders.forEach(holder => {
        const pageNum = parseInt(holder.getAttribute('data-pdf-page'), 10);
        if (!pageNum || isNaN(pageNum)) return;

        if (!window.mnshor._applyCachedThumbnail(holder, pageNum)) {
            holder.removeAttribute('data-loaded');
            if (window.mnshor._intersectionObserver) {
                window.mnshor._intersectionObserver.observe(holder);
            }
        }
    });
};

window.mnshor.initLazyPdfPreview = async function (containerId, byteArray) {
    if (!window.pdfjsLib) {
        const ready = await new Promise((resolve) => {
            const timeout = setTimeout(() => resolve(false), 10000);
            window.addEventListener('mnshor-pdfjs-ready', () => {
                clearTimeout(timeout);
                resolve(!!window.pdfjsLib);
            }, { once: true });
        });
        if (!ready) {
            console.error('PDF.js library is not loaded');
            return;
        }
    }

    if (!window.pdfjsLib.GlobalWorkerOptions.workerSrc) {
        window.pdfjsLib.GlobalWorkerOptions.workerSrc = '_content/Mnshor.UI/js/pdf.worker.min.mjs';
    }

    window.mnshor.disposePdfPreview();

    try {
        const uint8 = new Uint8Array(byteArray);
        const loadingTask = window.pdfjsLib.getDocument({
            data: uint8,
            wasmUrl: window.mnshor.pdfWasmUrl || '_content/Mnshor.UI/js/pdfjs/wasm/'
        });
        window.mnshor._pdfLoadingTask = loadingTask;
        window.mnshor._pdfDoc = await loadingTask.promise;

        window.mnshor._intersectionObserver = new IntersectionObserver((entries) => {
            entries.forEach(entry => {
                if (entry.isIntersecting) {
                    const holder = entry.target;
                    const pageNum = parseInt(holder.getAttribute('data-pdf-page'), 10);
                    if (pageNum && !isNaN(pageNum)) {
                        if (!window.mnshor._applyCachedThumbnail(holder, pageNum)) {
                            window.mnshor._renderSinglePage(pageNum);
                        }
                    }
                    window.mnshor._intersectionObserver.unobserve(holder);
                }
            });
        }, {
            root: null,
            rootMargin: '400px 0px',
            threshold: 0.01
        });

        const container = document.getElementById(containerId || 'pdf-thumbnails-grid');
        if (container) {
            window.mnshor._mutationObserver = new MutationObserver(() => {
                window.mnshor.syncLazyThumbnails(containerId);
            });
            window.mnshor._mutationObserver.observe(container, {
                childList: true,
                subtree: true,
                attributes: true,
                attributeFilter: ['data-pdf-page']
            });
        }

        window.mnshor.syncLazyThumbnails(containerId);
    } catch (err) {
        console.error('Error initializing lazy PDF preview:', err);
    }
};

window.mnshor.scrollToCard = function (cardElementId) {
    setTimeout(() => {
        const el = document.getElementById(cardElementId);
        if (el) {
            el.scrollIntoView({ behavior: 'smooth', block: 'center' });
            el.classList.add('card-jump-highlight');
            setTimeout(() => el.classList.remove('card-jump-highlight'), 1800);
        }
    }, 60);
};

// =========================================================================
// Sign PDF: High-Res Active Page Stage, Freehand Pad & 60fps Drag Placement
// =========================================================================

window.mnshor.renderHighResSignPage = async function (canvasId, pageNum) {
    if (!window.mnshor._pdfDoc) return null;
    const canvas = document.getElementById(canvasId);
    if (!canvas) return null;

    try {
        const page = await window.mnshor._pdfDoc.getPage(pageNum);
        const baseViewport = page.getViewport({ scale: 1.0 });
        const targetWidth = 740;
        const scale = targetWidth / baseViewport.width;
        const viewport = page.getViewport({ scale: scale });

        canvas.width = viewport.width;
        canvas.height = viewport.height;

        const ctx = canvas.getContext('2d');
        await page.render({
            canvas: canvas,
            canvasContext: ctx,
            viewport: viewport
        }).promise;

        return {
            width: baseViewport.width,
            height: baseViewport.height,
            aspect: baseViewport.width / baseViewport.height
        };
    } catch (err) {
        console.warn('Error rendering high-res sign page:', err);
        return null;
    }
};

window.mnshor._sigPadState = {
    canvas: null,
    ctx: null,
    drawing: false,
    points: [],
    hasInk: false,
    inkColor: '#0F172A',
    strokeWidth: 3.2
};

window.mnshor.initSignaturePad = function (canvasId, inkColor, strokeWidth) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    const state = window.mnshor._sigPadState;
    state.canvas = canvas;
    state.ctx = canvas.getContext('2d');
    state.inkColor = inkColor || '#0F172A';
    state.strokeWidth = strokeWidth || 3.2;
    state.drawing = false;
    state.points = [];
    state.hasInk = false;

    const ctx = state.ctx;
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';

    const getPos = (e) => {
        const rect = canvas.getBoundingClientRect();
        const scaleX = canvas.width / rect.width;
        const scaleY = canvas.height / rect.height;
        return {
            x: (e.clientX - rect.left) * scaleX,
            y: (e.clientY - rect.top) * scaleY
        };
    };

    canvas.onpointerdown = (e) => {
        e.preventDefault();
        canvas.setPointerCapture(e.pointerId);
        state.drawing = true;
        state.hasInk = true;
        const pt = getPos(e);
        state.points = [pt];

        ctx.strokeStyle = state.inkColor;
        ctx.fillStyle = state.inkColor;
        ctx.lineWidth = state.strokeWidth;

        ctx.beginPath();
        ctx.arc(pt.x, pt.y, state.strokeWidth * 0.45, 0, Math.PI * 2);
        ctx.fill();
    };

    canvas.onpointermove = (e) => {
        if (!state.drawing) return;
        e.preventDefault();
        const pt = getPos(e);
        state.points.push(pt);

        ctx.strokeStyle = state.inkColor;
        ctx.lineWidth = state.strokeWidth;
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';

        const pts = state.points;
        if (pts.length < 3) {
            ctx.beginPath();
            ctx.moveTo(pts[0].x, pts[0].y);
            ctx.lineTo(pt.x, pt.y);
            ctx.stroke();
            return;
        }

        const len = pts.length;
        const p0 = pts[len - 3];
        const p1 = pts[len - 2];
        const p2 = pts[len - 1];
        const mid1 = { x: (p0.x + p1.x) / 2, y: (p0.y + p1.y) / 2 };
        const mid2 = { x: (p1.x + p2.x) / 2, y: (p1.y + p2.y) / 2 };

        ctx.beginPath();
        ctx.moveTo(mid1.x, mid1.y);
        ctx.quadraticCurveTo(p1.x, p1.y, mid2.x, mid2.y);
        ctx.stroke();
    };

    const stopDraw = (e) => {
        if (!state.drawing) return;
        state.drawing = false;
        state.points = [];
    };

    canvas.onpointerup = stopDraw;
    canvas.onpointercancel = stopDraw;
};

window.mnshor.updateSignaturePadStyle = function (inkColor, strokeWidth) {
    const state = window.mnshor._sigPadState;
    if (inkColor) state.inkColor = inkColor;
    if (strokeWidth) state.strokeWidth = strokeWidth;
};

window.mnshor.clearSignaturePad = function (canvasId) {
    const canvas = document.getElementById(canvasId) || window.mnshor._sigPadState.canvas;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    window.mnshor._sigPadState.hasInk = false;
    window.mnshor._sigPadState.points = [];
};

window.mnshor.exportSignaturePadPng = function (canvasId) {
    const canvas = document.getElementById(canvasId) || window.mnshor._sigPadState.canvas;
    if (!canvas) return null;

    const ctx = canvas.getContext('2d');
    const w = canvas.width;
    const h = canvas.height;
    const imgData = ctx.getImageData(0, 0, w, h).data;

    let minX = w, minY = h, maxX = -1, maxY = -1;
    for (let y = 0; y < h; y++) {
        for (let x = 0; x < w; x++) {
            const alpha = imgData[(y * w + x) * 4 + 3];
            if (alpha > 10) {
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
    }

    if (maxX < minX || maxY < minY) {
        return null; // Pad is empty
    }

    const pad = 16;
    const cropX = Math.max(0, minX - pad);
    const cropY = Math.max(0, minY - pad);
    const cropW = Math.min(w - cropX, (maxX - minX + 1) + pad * 2);
    const cropH = Math.min(h - cropY, (maxY - minY + 1) + pad * 2);

    const outCanvas = document.createElement('canvas');
    outCanvas.width = Math.max(48, cropW);
    outCanvas.height = Math.max(32, cropH);
    const outCtx = outCanvas.getContext('2d');
    outCtx.drawImage(canvas, cropX, cropY, cropW, cropH, 0, 0, cropW, cropH);

    const dataUrl = outCanvas.toDataURL('image/png');
    const base64 = dataUrl.replace(/^data:image\/png;base64,/, '');
    return {
        base64: base64,
        aspectRatio: outCanvas.width / outCanvas.height
    };
};

window.mnshor.startSignFieldDrag = function (clientX, clientY, stageId, fieldDomId, fieldId, initXPct, initYPct, dotNetRef) {
    const stage = document.getElementById(stageId);
    const fieldEl = document.getElementById(fieldDomId);
    if (!stage || !fieldEl) return;

    const stageRect = stage.getBoundingClientRect();
    if (stageRect.width <= 0 || stageRect.height <= 0) return;

    let curXPct = initXPct;
    let curYPct = initYPct;

    const onMove = (e) => {
        const dx = (e.clientX - clientX) / stageRect.width;
        const dy = (e.clientY - clientY) / stageRect.height;

        curXPct = Math.max(0.0, Math.min(0.92, initXPct + dx));
        curYPct = Math.max(0.0, Math.min(0.94, initYPct + dy));

        fieldEl.style.left = (curXPct * 100).toFixed(2) + '%';
        fieldEl.style.top = (curYPct * 100).toFixed(2) + '%';
    };

    const onUp = () => {
        window.removeEventListener('pointermove', onMove);
        window.removeEventListener('pointerup', onUp);
        if (dotNetRef) {
            dotNetRef.invokeMethodAsync('OnFieldDraggedFromJs', fieldId, curXPct, curYPct);
        }
    };

    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
};

// =========================================================================
// PowerPoint (.pptx) <-> PDF: Render PDF Pages for PPTX Export via PDF.js
// =========================================================================
window.mnshor._pptxPdfTask = null;
window.mnshor._pptxPdfDoc = null;

window.mnshor._ensurePdfJsReady = async function () {
    if (!window.pdfjsLib) {
        const ready = await new Promise((resolve) => {
            const timeout = setTimeout(() => resolve(false), 10000);
            window.addEventListener('mnshor-pdfjs-ready', () => {
                clearTimeout(timeout);
                resolve(!!window.pdfjsLib);
            }, { once: true });
        });
        if (!ready) throw new Error('PDF.js library is not loaded');
    }

    if (!window.pdfjsLib.GlobalWorkerOptions.workerSrc) {
        window.pdfjsLib.GlobalWorkerOptions.workerSrc = '_content/Mnshor.UI/js/pdf.worker.min.mjs';
    }
};

window.mnshor.openPdfForPptx = async function (byteArray) {
    await window.mnshor.closePdfForPptx();
    await window.mnshor._ensurePdfJsReady();

    const uint8 = new Uint8Array(byteArray);
    const loadingTask = window.pdfjsLib.getDocument({
        data: uint8,
        wasmUrl: window.mnshor.pdfWasmUrl || '_content/Mnshor.UI/js/pdfjs/wasm/'
    });
    window.mnshor._pptxPdfTask = loadingTask;
    window.mnshor._pptxPdfDoc = await loadingTask.promise;
    return window.mnshor._pptxPdfDoc.numPages;
};

window.mnshor.renderSinglePdfPageForPptx = async function (pageNum, scale) {
    const pdfDoc = window.mnshor._pptxPdfDoc;
    if (!pdfDoc) throw new Error('PDF document is not open');
    if (pageNum < 1 || pageNum > pdfDoc.numPages) return null;

    const renderScale = scale && scale > 0 ? scale : 2.0;
    const page = await pdfDoc.getPage(pageNum);
    const baseViewport = page.getViewport({ scale: 1.0 });
    const viewport = page.getViewport({ scale: renderScale });

    const canvas = document.createElement('canvas');
    canvas.width = Math.round(viewport.width);
    canvas.height = Math.round(viewport.height);
    const ctx = canvas.getContext('2d');

    // Fill white background before rendering so transparent PDF pages don't turn black in JPEG
    ctx.fillStyle = '#FFFFFF';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    await page.render({
        canvas: canvas,
        canvasContext: ctx,
        viewport: viewport
    }).promise;

    const dataUrl = canvas.toDataURL('image/jpeg', 0.88);
    const base64 = dataUrl.replace(/^data:image\/jpeg;base64,/, '');

    return {
        pageNumber: pageNum,
        widthPoints: baseViewport.width,
        heightPoints: baseViewport.height,
        imageBase64: base64
    };
};

window.mnshor.closePdfForPptx = async function () {
    const task = window.mnshor._pptxPdfTask;
    window.mnshor._pptxPdfTask = null;
    window.mnshor._pptxPdfDoc = null;
    if (task && typeof task.destroy === 'function') {
        try { await task.destroy(); } catch { }
    }
};

window.mnshor.renderPdfPagesForPptx = async function (byteArray, pageNumbers, scale) {
    const results = [];
    try {
        const numPages = await window.mnshor.openPdfForPptx(byteArray);
        for (const pageNum of pageNumbers) {
            if (pageNum < 1 || pageNum > numPages) continue;
            const item = await window.mnshor.renderSinglePdfPageForPptx(pageNum, scale);
            if (item) results.push(item);
        }
    } finally {
        await window.mnshor.closePdfForPptx();
    }
    return results;
};

// =========================================================================
// PDF to Images (JPG / PNG / WebP): Page-by-Page High-DPI Renderer via PDF.js
// =========================================================================
window.mnshor._imgPdfTask = null;
window.mnshor._imgPdfDoc = null;

window.mnshor.openPdfForImages = async function (byteArray) {
    await window.mnshor.closePdfForImages();
    await window.mnshor._ensurePdfJsReady();

    const uint8 = new Uint8Array(byteArray);
    const loadingTask = window.pdfjsLib.getDocument({
        data: uint8,
        wasmUrl: window.mnshor.pdfWasmUrl || '_content/Mnshor.UI/js/pdfjs/wasm/'
    });
    window.mnshor._imgPdfTask = loadingTask;
    window.mnshor._imgPdfDoc = await loadingTask.promise;
    return window.mnshor._imgPdfDoc.numPages;
};

window.mnshor.renderSinglePdfPageToImage = async function (pageNum, scale, mimeType, quality) {
    const pdfDoc = window.mnshor._imgPdfDoc;
    if (!pdfDoc) throw new Error('PDF document is not open');
    if (pageNum < 1 || pageNum > pdfDoc.numPages) return null;

    const renderScale = scale && scale > 0 ? scale : 2.08;
    const targetMime = mimeType || 'image/jpeg';
    const targetQuality = (typeof quality === 'number' && quality > 0 && quality <= 1) ? quality : 0.9;

    const page = await pdfDoc.getPage(pageNum);
    const viewport = page.getViewport({ scale: renderScale });

    const canvas = document.createElement('canvas');
    canvas.width = Math.round(viewport.width);
    canvas.height = Math.round(viewport.height);
    const ctx = canvas.getContext('2d');

    // Fill white background for JPEG (and default PDF white page) so transparent areas never turn black
    ctx.fillStyle = '#FFFFFF';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    await page.render({
        canvas: canvas,
        canvasContext: ctx,
        viewport: viewport
    }).promise;

    const dataUrl = targetMime === 'image/png'
        ? canvas.toDataURL('image/png')
        : canvas.toDataURL(targetMime, targetQuality);

    const commaIdx = dataUrl.indexOf(',');
    const base64 = commaIdx >= 0 ? dataUrl.substring(commaIdx + 1) : '';

    return {
        pageNumber: pageNum,
        widthPx: canvas.width,
        heightPx: canvas.height,
        imageBase64: base64
    };
};

window.mnshor.closePdfForImages = async function () {
    const task = window.mnshor._imgPdfTask;
    window.mnshor._imgPdfTask = null;
    window.mnshor._imgPdfDoc = null;
    if (task && typeof task.destroy === 'function') {
        try { await task.destroy(); } catch { }
    }
};

// =========================================================================
// PWA Install Prompt Helper (Android Chrome / Desktop Edge & Chrome / iOS)
// =========================================================================
window.mnshor._deferredInstallPrompt = null;
window.mnshor._pwaDotNetRef = null;

window.addEventListener('beforeinstallprompt', (e) => {
    e.preventDefault();
    window.mnshor._deferredInstallPrompt = e;
    if (window.mnshor._pwaDotNetRef) {
        window.mnshor._pwaDotNetRef.invokeMethodAsync('OnPwaInstallAvailable').catch(() => { });
    }
});

window.addEventListener('appinstalled', () => {
    window.mnshor._deferredInstallPrompt = null;
    if (window.mnshor._pwaDotNetRef) {
        window.mnshor._pwaDotNetRef.invokeMethodAsync('OnPwaInstalled').catch(() => { });
    }
});

window.mnshor.initPwaInstall = function (dotNetRef) {
    window.mnshor._pwaDotNetRef = dotNetRef;
    const isStandalone = window.matchMedia('(display-mode: standalone)').matches
        || window.navigator.standalone === true;
    const ua = navigator.userAgent || '';
    const isIos = /iPad|iPhone|iPod/.test(ua) && !window.MSStream;
    return {
        canInstall: !isStandalone && window.mnshor._deferredInstallPrompt !== null,
        isIosInstallable: !isStandalone && isIos,
        isStandalone: isStandalone
    };
};

window.mnshor.triggerPwaInstall = async function () {
    const promptEvent = window.mnshor._deferredInstallPrompt;
    if (!promptEvent) return false;
    promptEvent.prompt();
    const choice = await promptEvent.userChoice;
    if (choice && choice.outcome === 'accepted') {
        window.mnshor._deferredInstallPrompt = null;
        return true;
    }
    return false;
};


// =========================================================
// Ctrl+K Command Search Helpers
// =========================================================
window.mnshor._cmdSearchHandler = null;

window.mnshor.isMacPlatform = function () {
    const platform = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || navigator.userAgent || '';
    return /mac|iphone|ipad|ipod/i.test(platform);
};

window.mnshor.initCommandSearch = function (dotNetRef) {
    if (window.mnshor._cmdSearchHandler) {
        window.removeEventListener('keydown', window.mnshor._cmdSearchHandler);
    }
    window.mnshor._cmdSearchHandler = function (e) {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key && e.key.toLowerCase() === 'k') {
            e.preventDefault();
            if (dotNetRef) {
                dotNetRef.invokeMethodAsync('ToggleSearchModal').catch(() => { });
            }
        }
    };
    window.addEventListener('keydown', window.mnshor._cmdSearchHandler);
};

window.mnshor.disposeCommandSearch = function () {
    if (window.mnshor._cmdSearchHandler) {
        window.removeEventListener('keydown', window.mnshor._cmdSearchHandler);
        window.mnshor._cmdSearchHandler = null;
    }
};

window.mnshor.focusElement = function (elementId) {
    const el = document.getElementById(elementId);
    if (el && typeof el.focus === 'function') {
        setTimeout(() => el.focus(), 10);
    }
};


// =========================================================
// Blur / Redact PDF Interactive Canvas Helpers
// =========================================================
window.mnshor._blurStageState = {};

window.mnshor.initBlurStage = function (stageId, dotNetRef) {
    window.mnshor.disposeBlurStage(stageId);
    const stage = document.getElementById(stageId);
    if (!stage) return;

    let isDrawing = false;
    let startX = 0;
    let startY = 0;
    let marquee = null;

    const getRelPos = (e) => {
        const rect = stage.getBoundingClientRect();
        const x = Math.max(0, Math.min(rect.width, e.clientX - rect.left));
        const y = Math.max(0, Math.min(rect.height, e.clientY - rect.top));
        return { x, y, width: rect.width, height: rect.height };
    };

    const onPointerDown = (e) => {
        if (e.button !== 0 && e.pointerType === 'mouse') return;
        if (e.target && e.target.closest && e.target.closest('.blur-region-box')) return;

        const pos = getRelPos(e);
        if (pos.width <= 0 || pos.height <= 0) return;

        isDrawing = true;
        startX = pos.x;
        startY = pos.y;

        marquee = document.createElement('div');
        marquee.className = 'blur-draw-marquee';
        marquee.style.left = startX + 'px';
        marquee.style.top = startY + 'px';
        marquee.style.width = '0px';
        marquee.style.height = '0px';
        stage.appendChild(marquee);

        if (stage.setPointerCapture) {
            try { stage.setPointerCapture(e.pointerId); } catch { }
        }
        e.preventDefault();
    };

    const onPointerMove = (e) => {
        if (!isDrawing || !marquee) return;
        const pos = getRelPos(e);
        const left = Math.min(startX, pos.x);
        const top = Math.min(startY, pos.y);
        const width = Math.abs(pos.x - startX);
        const height = Math.abs(pos.y - startY);

        marquee.style.left = left + 'px';
        marquee.style.top = top + 'px';
        marquee.style.width = width + 'px';
        marquee.style.height = height + 'px';
    };

    const finishDraw = (e) => {
        if (!isDrawing) return;
        isDrawing = false;
        const pos = getRelPos(e);

        if (marquee && marquee.parentNode) {
            marquee.parentNode.removeChild(marquee);
        }
        marquee = null;

        if (stage.releasePointerCapture) {
            try { stage.releasePointerCapture(e.pointerId); } catch { }
        }

        const left = Math.min(startX, pos.x);
        const top = Math.min(startY, pos.y);
        const width = Math.abs(pos.x - startX);
        const height = Math.abs(pos.y - startY);

        const xPct = left / pos.width;
        const yPct = top / pos.height;
        const wPct = width / pos.width;
        const hPct = height / pos.height;

        if (wPct >= 0.008 && hPct >= 0.008 && dotNetRef) {
            dotNetRef.invokeMethodAsync('OnBlurRegionDrawn', xPct, yPct, wPct, hPct).catch(() => { });
        }
    };

    stage.addEventListener('pointerdown', onPointerDown);
    stage.addEventListener('pointermove', onPointerMove);
    stage.addEventListener('pointerup', finishDraw);
    stage.addEventListener('pointercancel', finishDraw);

    window.mnshor._blurStageState[stageId] = { stage, onPointerDown, onPointerMove, finishDraw };
};

window.mnshor.disposeBlurStage = function (stageId) {
    const state = window.mnshor._blurStageState[stageId];
    if (!state) return;
    const { stage, onPointerDown, onPointerMove, finishDraw } = state;
    stage.removeEventListener('pointerdown', onPointerDown);
    stage.removeEventListener('pointermove', onPointerMove);
    stage.removeEventListener('pointerup', finishDraw);
    stage.removeEventListener('pointercancel', finishDraw);
    delete window.mnshor._blurStageState[stageId];
};

window.mnshor.renderBlurredPdfPageBytes = async function (pageNum, regions) {
    if (!window.mnshor._pdfDoc) {
        throw new Error('PDF document is not loaded.');
    }

    const page = await window.mnshor._pdfDoc.getPage(pageNum);
    const scale = 2.0;
    const viewport = page.getViewport({ scale });

    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(viewport.width));
    canvas.height = Math.max(1, Math.round(viewport.height));
    const ctx = canvas.getContext('2d', { willReadFrequently: true });

    // Fill white background before rendering PDF page
    ctx.fillStyle = '#FFFFFF';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    await page.render({ canvasContext: ctx, viewport }).promise;

    // Keep an unmodified snapshot of the rendered page for clean blur/pixelate sampling
    const srcCanvas = document.createElement('canvas');
    srcCanvas.width = canvas.width;
    srcCanvas.height = canvas.height;
    srcCanvas.getContext('2d').drawImage(canvas, 0, 0);

    for (const r of (regions || [])) {
        const rx = Math.max(0, Math.floor(r.xPercent * canvas.width));
        const ry = Math.max(0, Math.floor(r.yPercent * canvas.height));
        const rw = Math.max(1, Math.min(canvas.width - rx, Math.ceil(r.widthPercent * canvas.width)));
        const rh = Math.max(1, Math.min(canvas.height - ry, Math.ceil(r.heightPercent * canvas.height)));
        const intensity = Math.max(4, Math.min(48, Number(r.intensity) || 16));

        if (r.mode === 2) {
            // Blackout (solid redaction bar)
            ctx.save();
            ctx.fillStyle = '#0F172A';
            ctx.fillRect(rx, ry, rw, rh);
            ctx.restore();
        } else if (r.mode === 1) {
            // Pixelate (Mosaic)
            const blockSize = Math.max(6, Math.round(intensity * 0.9));
            const smallW = Math.max(1, Math.round(rw / blockSize));
            const smallH = Math.max(1, Math.round(rh / blockSize));

            const tmp = document.createElement('canvas');
            tmp.width = smallW;
            tmp.height = smallH;
            const tCtx = tmp.getContext('2d');
            tCtx.imageSmoothingEnabled = true;
            tCtx.drawImage(srcCanvas, rx, ry, rw, rh, 0, 0, smallW, smallH);

            ctx.save();
            ctx.imageSmoothingEnabled = false;
            ctx.drawImage(tmp, 0, 0, smallW, smallH, rx, ry, rw, rh);
            ctx.restore();
        } else {
            // Gaussian Blur (with padding to avoid dark edge bleeding)
            const pad = Math.ceil(intensity * 2);
            const sx = Math.max(0, rx - pad);
            const sy = Math.max(0, ry - pad);
            const sw = Math.min(canvas.width - sx, rw + pad * 2);
            const sh = Math.min(canvas.height - sy, rh + pad * 2);

            const tmp = document.createElement('canvas');
            tmp.width = sw;
            tmp.height = sh;
            const tCtx = tmp.getContext('2d');
            tCtx.filter = `blur(${intensity}px)`;
            tCtx.drawImage(srcCanvas, sx, sy, sw, sh, 0, 0, sw, sh);

            ctx.save();
            ctx.beginPath();
            ctx.rect(rx, ry, rw, rh);
            ctx.clip();
            ctx.drawImage(tmp, sx, sy);
            ctx.restore();
        }
    }

    const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.92));
    const buf = await blob.arrayBuffer();
    return new Uint8Array(buf);
};
