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
        canvas.dir = 'ltr';
        canvas.width = viewport.width;
        canvas.height = viewport.height;
        const ctx = canvas.getContext('2d');
        ctx.direction = 'ltr';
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
        canvas.dir = 'ltr';
        canvas.width = viewport.width;
        canvas.height = viewport.height;

        const context = canvas.getContext('2d');
        context.direction = 'ltr';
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

        canvas.dir = 'ltr';
        canvas.width = viewport.width;
        canvas.height = viewport.height;

        const ctx = canvas.getContext('2d');
        ctx.direction = 'ltr';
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
    return true;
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
    canvas.dir = 'ltr';
    ctx.direction = 'ltr';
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
    canvas.dir = 'ltr';
    ctx.direction = 'ltr';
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
        widthPoints: viewport.width / renderScale,
        heightPoints: viewport.height / renderScale,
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
// Blur / Redact PDF Interactive Canvas Helpers (Desktop + Mobile Touch)
// =========================================================
window.mnshor._blurStageState = {};

window.mnshor.initBlurStage = function (stageId, dotNetRef) {
    window.mnshor.disposeBlurStage(stageId);
    const stage = document.getElementById(stageId);
    if (!stage) return;

    let isDrawing = false;
    let activePointerId = null;
    let startX = 0;
    let startY = 0;
    let lastX = 0;
    let lastY = 0;
    let marquee = null;

    const getRelPosFromClient = (clientX, clientY) => {
        const rect = stage.getBoundingClientRect();
        const x = Math.max(0, Math.min(rect.width, clientX - rect.left));
        const y = Math.max(0, Math.min(rect.height, clientY - rect.top));
        return { x, y, width: rect.width, height: rect.height };
    };

    const startDraw = (clientX, clientY, target) => {
        if (target && target.closest && target.closest('.blur-region-box, .redact-region-box, .blur-region-delete-btn, button')) return false;

        const pos = getRelPosFromClient(clientX, clientY);
        if (pos.width <= 0 || pos.height <= 0) return false;

        isDrawing = true;
        startX = pos.x;
        startY = pos.y;
        lastX = pos.x;
        lastY = pos.y;

        if (marquee && marquee.parentNode) {
            marquee.parentNode.removeChild(marquee);
        }
        marquee = document.createElement('div');
        marquee.className = 'blur-draw-marquee';
        marquee.style.left = startX + 'px';
        marquee.style.top = startY + 'px';
        marquee.style.width = '0px';
        marquee.style.height = '0px';
        stage.appendChild(marquee);
        return true;
    };

    const moveDraw = (clientX, clientY) => {
        if (!isDrawing || !marquee) return;
        const pos = getRelPosFromClient(clientX, clientY);
        lastX = pos.x;
        lastY = pos.y;

        const left = Math.min(startX, pos.x);
        const top = Math.min(startY, pos.y);
        const width = Math.abs(pos.x - startX);
        const height = Math.abs(pos.y - startY);

        marquee.style.left = left + 'px';
        marquee.style.top = top + 'px';
        marquee.style.width = width + 'px';
        marquee.style.height = height + 'px';
    };

    const endDraw = (clientX, clientY) => {
        if (!isDrawing) return;
        isDrawing = false;

        const rect = stage.getBoundingClientRect();
        const endPos = (typeof clientX === 'number' && typeof clientY === 'number')
            ? getRelPosFromClient(clientX, clientY)
            : { x: lastX, y: lastY, width: rect.width, height: rect.height };

        if (marquee && marquee.parentNode) {
            marquee.parentNode.removeChild(marquee);
        }
        marquee = null;

        if (endPos.width <= 0 || endPos.height <= 0) return;

        const left = Math.min(startX, endPos.x);
        const top = Math.min(startY, endPos.y);
        const width = Math.abs(endPos.x - startX);
        const height = Math.abs(endPos.y - startY);

        const xPct = left / endPos.width;
        const yPct = top / endPos.height;
        const wPct = width / endPos.width;
        const hPct = height / endPos.height;

        if (wPct >= 0.008 && hPct >= 0.008 && dotNetRef) {
            dotNetRef.invokeMethodAsync('OnBlurRegionDrawn', xPct, yPct, wPct, hPct).catch(() => { });
        }
    };

    // Mouse / Pen via Pointer Events
    const onPointerDown = (e) => {
        if (e.pointerType === 'touch') return; // Handled via dedicated non-passive touch events for iOS/Android reliability
        if (e.button !== 0) return;
        if (!startDraw(e.clientX, e.clientY, e.target)) return;

        activePointerId = e.pointerId;
        if (stage.setPointerCapture) {
            try { stage.setPointerCapture(e.pointerId); } catch { }
        }
        e.preventDefault();
    };

    const onPointerMove = (e) => {
        if (e.pointerType === 'touch' || !isDrawing || e.pointerId !== activePointerId) return;
        moveDraw(e.clientX, e.clientY);
    };

    const onPointerUp = (e) => {
        if (e.pointerType === 'touch' || !isDrawing || e.pointerId !== activePointerId) return;
        if (stage.releasePointerCapture) {
            try { stage.releasePointerCapture(e.pointerId); } catch { }
        }
        activePointerId = null;
        endDraw(e.clientX, e.clientY);
    };

    // Dedicated Touch Events (prevents iOS Safari & Android Chrome scroll hijacking)
    const onTouchStart = (e) => {
        if (!e.touches || e.touches.length !== 1) return;
        const t = e.touches[0];
        if (!startDraw(t.clientX, t.clientY, e.target)) return;
        e.preventDefault();
    };

    const onTouchMove = (e) => {
        if (!isDrawing || !e.touches || e.touches.length === 0) return;
        const t = e.touches[0];
        moveDraw(t.clientX, t.clientY);
        e.preventDefault();
    };

    const onTouchEnd = (e) => {
        if (!isDrawing) return;
        const t = (e.changedTouches && e.changedTouches.length > 0) ? e.changedTouches[0] : null;
        endDraw(t ? t.clientX : undefined, t ? t.clientY : undefined);
    };

    stage.addEventListener('pointerdown', onPointerDown);
    stage.addEventListener('pointermove', onPointerMove);
    stage.addEventListener('pointerup', onPointerUp);
    stage.addEventListener('pointercancel', onPointerUp);
    stage.addEventListener('touchstart', onTouchStart, { passive: false });
    stage.addEventListener('touchmove', onTouchMove, { passive: false });
    stage.addEventListener('touchend', onTouchEnd);
    stage.addEventListener('touchcancel', onTouchEnd);

    window.mnshor._blurStageState[stageId] = {
        stage,
        onPointerDown,
        onPointerMove,
        onPointerUp,
        onTouchStart,
        onTouchMove,
        onTouchEnd
    };
};

window.mnshor.disposeBlurStage = function (stageId) {
    const state = window.mnshor._blurStageState[stageId];
    if (!state) return;
    const { stage, onPointerDown, onPointerMove, onPointerUp, onTouchStart, onTouchMove, onTouchEnd } = state;
    stage.removeEventListener('pointerdown', onPointerDown);
    stage.removeEventListener('pointermove', onPointerMove);
    stage.removeEventListener('pointerup', onPointerUp);
    stage.removeEventListener('pointercancel', onPointerUp);
    stage.removeEventListener('touchstart', onTouchStart);
    stage.removeEventListener('touchmove', onTouchMove);
    stage.removeEventListener('touchend', onTouchEnd);
    stage.removeEventListener('touchcancel', onTouchEnd);
    delete window.mnshor._blurStageState[stageId];
};

// Cross-browser 3-pass separable box blur (works identically on iOS Safari, Android, and Desktop)
window.mnshor._applyBoxBlurRgba = function (data, width, height, radius) {
    const r = Math.max(1, Math.min(40, Math.round(radius)));
    const tmp = new Uint8ClampedArray(data.length);
    const windowSize = r * 2 + 1;

    for (let pass = 0; pass < 3; pass++) {
        // Horizontal pass: data -> tmp
        for (let y = 0; y < height; y++) {
            const rowOffset = y * width * 4;
            let rSum = 0, gSum = 0, bSum = 0, aSum = 0;

            for (let i = -r; i <= r; i++) {
                const x = Math.max(0, Math.min(width - 1, i));
                const idx = rowOffset + x * 4;
                rSum += data[idx];
                gSum += data[idx + 1];
                bSum += data[idx + 2];
                aSum += data[idx + 3];
            }

            for (let x = 0; x < width; x++) {
                const outIdx = rowOffset + x * 4;
                tmp[outIdx] = (rSum / windowSize) | 0;
                tmp[outIdx + 1] = (gSum / windowSize) | 0;
                tmp[outIdx + 2] = (bSum / windowSize) | 0;
                tmp[outIdx + 3] = (aSum / windowSize) | 0;

                const removeX = Math.max(0, x - r);
                const addX = Math.min(width - 1, x + r + 1);
                const remIdx = rowOffset + removeX * 4;
                const addIdx = rowOffset + addX * 4;

                rSum += data[addIdx] - data[remIdx];
                gSum += data[addIdx + 1] - data[remIdx + 1];
                bSum += data[addIdx + 2] - data[remIdx + 2];
                aSum += data[addIdx + 3] - data[remIdx + 3];
            }
        }

        // Vertical pass: tmp -> data
        for (let x = 0; x < width; x++) {
            let rSum = 0, gSum = 0, bSum = 0, aSum = 0;

            for (let i = -r; i <= r; i++) {
                const y = Math.max(0, Math.min(height - 1, i));
                const idx = (y * width + x) * 4;
                rSum += tmp[idx];
                gSum += tmp[idx + 1];
                bSum += tmp[idx + 2];
                aSum += tmp[idx + 3];
            }

            for (let y = 0; y < height; y++) {
                const outIdx = (y * width + x) * 4;
                data[outIdx] = (rSum / windowSize) | 0;
                data[outIdx + 1] = (gSum / windowSize) | 0;
                data[outIdx + 2] = (bSum / windowSize) | 0;
                data[outIdx + 3] = (aSum / windowSize) | 0;

                const removeY = Math.max(0, y - r);
                const addY = Math.min(height - 1, y + r + 1);
                const remIdx = (removeY * width + x) * 4;
                const addIdx = (addY * width + x) * 4;

                rSum += tmp[addIdx] - tmp[remIdx];
                gSum += tmp[addIdx + 1] - tmp[remIdx + 1];
                bSum += tmp[addIdx + 2] - tmp[remIdx + 2];
                aSum += tmp[addIdx + 3] - tmp[remIdx + 3];
            }
        }
    }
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
    canvas.dir = 'ltr';
    ctx.direction = 'ltr';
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
            // True cross-browser Gaussian approximation (3-pass separable box blur on ImageData)
            const pad = Math.min(48, Math.ceil(intensity * 1.5));
            const sx = Math.max(0, rx - pad);
            const sy = Math.max(0, ry - pad);
            const sw = Math.min(canvas.width - sx, rw + pad * 2);
            const sh = Math.min(canvas.height - sy, rh + pad * 2);

            const tmp = document.createElement('canvas');
            tmp.width = sw;
            tmp.height = sh;
            const tCtx = tmp.getContext('2d', { willReadFrequently: true });
            tCtx.drawImage(srcCanvas, sx, sy, sw, sh, 0, 0, sw, sh);

            const imgData = tCtx.getImageData(0, 0, sw, sh);
            window.mnshor._applyBoxBlurRgba(imgData.data, sw, sh, intensity);
            tCtx.putImageData(imgData, 0, 0);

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

// =========================================================
// Compliance-Grade Redact PDF Helpers
// =========================================================
window.mnshor._redactContrastColor = function (hex) {
    if (!hex || typeof hex !== 'string') return '#FFFFFF';
    const clean = hex.replace('#', '').trim();
    const full = clean.length === 3
        ? clean[0] + clean[0] + clean[1] + clean[1] + clean[2] + clean[2]
        : clean;
    if (full.length !== 6) return '#FFFFFF';
    const r = parseInt(full.slice(0, 2), 16);
    const g = parseInt(full.slice(2, 4), 16);
    const b = parseInt(full.slice(4, 6), 16);
    const luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
    return luminance > 0.58 ? '#0F172A' : '#FFFFFF';
};

window.mnshor.renderRedactedPdfPageBytes = async function (pageNum, regions) {
    if (!window.mnshor._pdfDoc) {
        throw new Error('PDF document is not loaded.');
    }

    const page = await window.mnshor._pdfDoc.getPage(pageNum);
    const scale = 2.0;
    const viewport = page.getViewport({ scale });

    const canvas = document.createElement('canvas');
    canvas.dir = 'ltr';
    canvas.width = Math.max(1, Math.round(viewport.width));
    canvas.height = Math.max(1, Math.round(viewport.height));
    const ctx = canvas.getContext('2d');
    ctx.direction = 'ltr';

    ctx.fillStyle = '#FFFFFF';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    await page.render({ canvasContext: ctx, viewport }).promise;

    for (const r of (regions || [])) {
        const rx = Math.max(0, Math.floor(r.xPercent * canvas.width));
        const ry = Math.max(0, Math.floor(r.yPercent * canvas.height));
        const rw = Math.max(1, Math.min(canvas.width - rx, Math.ceil(r.widthPercent * canvas.width)));
        const rh = Math.max(1, Math.min(canvas.height - ry, Math.ceil(r.heightPercent * canvas.height)));
        const fill = (r.colorHex && /^#[0-9a-fA-F]{3,6}$/.test(r.colorHex)) ? r.colorHex : '#000000';

        // Solid opaque overwrite directly onto flattened page pixels
        ctx.save();
        ctx.globalAlpha = 1.0;
        ctx.fillStyle = fill;
        ctx.fillRect(rx, ry, rw, rh);

        const label = (r.label || '').trim();
        if (label && rw >= 24 && rh >= 12) {
            const textColor = window.mnshor._redactContrastColor(fill);
            ctx.direction = window.mnshor._hasArabicChars(label) ? 'rtl' : 'ltr';
            ctx.fillStyle = textColor;
            ctx.textAlign = 'center';
            ctx.textBaseline = 'middle';
            let fontSize = Math.max(9, Math.min(28, Math.floor(rh * 0.56)));
            ctx.font = `700 ${fontSize}px system-ui, -apple-system, "Segoe UI", sans-serif`;
            while (fontSize > 8 && ctx.measureText(label).width > rw - 8) {
                fontSize -= 1;
                ctx.font = `700 ${fontSize}px system-ui, -apple-system, "Segoe UI", sans-serif`;
            }
            ctx.beginPath();
            ctx.rect(rx + 2, ry + 1, Math.max(1, rw - 4), Math.max(1, rh - 2));
            ctx.clip();
            ctx.fillText(label, rx + rw / 2, ry + rh / 2);
        }
        ctx.restore();
    }

    // Export lossless PNG so opaque redaction bars remain crisp with zero chroma ringing
    const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/png'));
    const buf = await blob.arrayBuffer();
    return new Uint8Array(buf);
};

window.mnshor._stripInvisibleBidi = function (str) {
    if (!str) return '';
    return str
        .normalize('NFKC')
        .replace(/[\u200B-\u200F\u202A-\u202E\u2066-\u2069\uFEFF]/g, '')
        .replace(/\u00A0/g, ' ');
};

window.mnshor._normalizeArabicText = function (str) {
    if (!str) return '';
    return window.mnshor._stripInvisibleBidi(str)
        .replace(/[\u064B-\u065F\u0670\u0640]/g, '')
        .replace(/[أإآٱ]/g, 'ا')
        .replace(/ى/g, 'ي')
        .replace(/ة/g, 'ه');
};

window.mnshor._hasArabicChars = function (str) {
    return /[\u0600-\u06FF\u0750-\u077F\uFB50-\uFDFF\uFE70-\uFEFF]/.test(str || '');
};

window.mnshor.searchPdfTextRegions = async function (query, isRegex, caseSensitive, maxMatches) {
    if (!window.mnshor._pdfDoc) {
        throw new Error('PDF document is not loaded.');
    }
    if (!query || !query.trim()) {
        return [];
    }

    const limit = Math.max(1, Math.min(500, Number(maxMatches) || 200));
    const flags = caseSensitive ? 'g' : 'gi';
    const isArabicQuery = !isRegex && window.mnshor._hasArabicChars(query);

    let pattern;
    if (isRegex) {
        pattern = new RegExp(query, flags);
    } else {
        const baseQuery = isArabicQuery ? window.mnshor._normalizeArabicText(query.trim()) : query.trim();
        const escaped = baseQuery.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        pattern = new RegExp(escaped, flags);
    }

    const reversedArabicPattern = isArabicQuery
        ? new RegExp(
            Array.from(window.mnshor._normalizeArabicText(query.trim())).reverse().join('').replace(/[.*+?^${}()|[\]\\]/g, '\\$&'),
            flags)
        : null;

    const results = [];
    const seenKeys = new Set();
    const numPages = window.mnshor._pdfDoc.numPages;

    const pushResult = (pageNum, minX, maxX, minY, maxY, viewport, matchedText) => {
        if (results.length >= limit) return;
        if (!(minX < maxX && minY < maxY && viewport.width > 0 && viewport.height > 0)) return;
        const padX = 2.0;
        const padY = 1.5;
        const xPct = Math.max(0, (minX - padX) / viewport.width);
        const yPct = Math.max(0, (minY - padY) / viewport.height);
        const wPct = Math.min(1 - xPct, (maxX - minX + padX * 2) / viewport.width);
        const hPct = Math.min(1 - yPct, (maxY - minY + padY * 2) / viewport.height);
        if (wPct <= 0.002 || hPct <= 0.002) return;

        const key = `${pageNum}:${Math.round(xPct * 200)}:${Math.round(yPct * 200)}:${Math.round(wPct * 200)}:${Math.round(hPct * 200)}`;
        if (seenKeys.has(key)) return;
        seenKeys.add(key);

        results.push({
            pageNumber: pageNum,
            xPercent: xPct,
            yPercent: yPct,
            widthPercent: wPct,
            heightPercent: hPct,
            matchedText
        });
    };

    const searchOrderedItems = (pageNum, orderedItems, isRtlLine, viewport, activePattern, normalizeForArabic) => {
        let lineText = '';
        const spans = [];
        let prevEdge = null;

        for (const box of orderedItems) {
            const rawStr = normalizeForArabic
                ? window.mnshor._normalizeArabicText(box.str)
                : window.mnshor._stripInvisibleBidi(box.str);
            if (!rawStr) continue;

            if (prevEdge !== null) {
                const gap = isRtlLine ? (prevEdge - box.xRight) : (box.xLeft - prevEdge);
                if (gap > Math.max(1.5, box.height * 0.2)) {
                    lineText += ' ';
                }
            }
            const start = lineText.length;
            lineText += rawStr;
            const end = lineText.length;
            spans.push({ start, end, box, isRtlItem: isRtlLine || window.mnshor._hasArabicChars(box.str) });
            prevEdge = isRtlLine
                ? Math.min(prevEdge ?? box.xLeft, box.xLeft)
                : Math.max(prevEdge ?? box.xRight, box.xRight);
        }

        if (!lineText) return;
        activePattern.lastIndex = 0;
        let match;
        while ((match = activePattern.exec(lineText)) !== null && results.length < limit) {
            const mStart = match.index;
            const mEnd = mStart + match[0].length;
            if (mEnd === mStart) {
                activePattern.lastIndex++;
                continue;
            }

            let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
            for (const s of spans) {
                const overlapStart = Math.max(mStart, s.start);
                const overlapEnd = Math.min(mEnd, s.end);
                if (overlapEnd <= overlapStart) continue;

                const len = Math.max(1, s.end - s.start);
                const fStart = (overlapStart - s.start) / len;
                const fEnd = (overlapEnd - s.start) / len;
                const itemW = s.box.xRight - s.box.xLeft;

                let ox1, ox2;
                if (s.isRtlItem) {
                    ox1 = s.box.xRight - itemW * fEnd;
                    ox2 = s.box.xRight - itemW * fStart;
                } else {
                    ox1 = s.box.xLeft + itemW * fStart;
                    ox2 = s.box.xLeft + itemW * fEnd;
                }

                if (ox1 < minX) minX = ox1;
                if (ox2 > maxX) maxX = ox2;
                if (s.box.yTop < minY) minY = s.box.yTop;
                if (s.box.yBottom > maxY) maxY = s.box.yBottom;
            }

            pushResult(pageNum, minX, maxX, minY, maxY, viewport, match[0]);
        }
    };

    for (let pageNum = 1; pageNum <= numPages && results.length < limit; pageNum++) {
        const page = await window.mnshor._pdfDoc.getPage(pageNum);
        const viewport = page.getViewport({ scale: 1.0 });
        const textContent = await page.getTextContent();
        const items = textContent.items || [];
        if (items.length === 0) continue;

        const lines = [];
        for (const item of items) {
            const str = item.str || '';
            if (!str) continue;

            const tx = window.pdfjsLib.Util.transform(viewport.transform, item.transform);
            const fontHeight = Math.max(4, Math.hypot(tx[2], tx[3]) || Math.abs(item.height || 10));
            const x = tx[4];
            const yBaseline = tx[5];
            const width = Math.max(1, Math.abs(item.width || 0));
            const yTop = yBaseline - fontHeight * 0.92;
            const yBottom = yBaseline + fontHeight * 0.24;

            const box = {
                str,
                xLeft: Math.min(x, x + width),
                xRight: Math.max(x, x + width),
                yTop,
                yBottom,
                yMid: (yTop + yBottom) / 2,
                height: fontHeight
            };

            let targetLine = null;
            for (let i = lines.length - 1; i >= Math.max(0, lines.length - 4); i--) {
                const line = lines[i];
                const tol = Math.max(line.avgHeight, box.height) * 0.55;
                if (Math.abs(line.yMid - box.yMid) <= tol) {
                    targetLine = line;
                    break;
                }
            }

            if (!targetLine) {
                lines.push({
                    items: [box],
                    yMid: box.yMid,
                    avgHeight: box.height
                });
            } else {
                targetLine.items.push(box);
                targetLine.yMid = (targetLine.yMid + box.yMid) / 2;
                targetLine.avgHeight = (targetLine.avgHeight + box.height) / 2;
            }
        }

        for (const line of lines) {
            if (results.length >= limit) break;
            const lineHasArabic = line.items.some((b) => window.mnshor._hasArabicChars(b.str));

            if (lineHasArabic) {
                const rtlSorted = [...line.items].sort((a, b) => b.xRight - a.xRight);
                searchOrderedItems(pageNum, rtlSorted, true, viewport, pattern, isArabicQuery);
                if (reversedArabicPattern) {
                    const ltrSorted = [...line.items].sort((a, b) => a.xLeft - b.xLeft);
                    searchOrderedItems(pageNum, ltrSorted, false, viewport, reversedArabicPattern, true);
                }
            } else {
                const ltrSorted = [...line.items].sort((a, b) => a.xLeft - b.xLeft);
                searchOrderedItems(pageNum, ltrSorted, false, viewport, pattern, false);
            }
        }
    }

    return results;
};

// =========================================================================
// 100% Self-Hosted Local OCR Pipeline (Tesseract.js v7 LSTM WASM + Arabic/English)
// Zero external CDN calls. Lazy-loaded only when OCR is invoked.
// =========================================================================

window.mnshor._ocrPdfTask = null;
window.mnshor._ocrPdfDoc = null;
window.mnshor._ocrWorker = null;
window.mnshor._ocrWorkerLang = null;
window.mnshor._ocrActiveDotNetRef = null;
window.mnshor._ocrActivePageNum = 0;
window.mnshor._tesseractScriptPromise = null;

window.mnshor._supportsWasmSimd = function () {
    try {
        return typeof WebAssembly === 'object' && WebAssembly.validate(new Uint8Array([
            0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123, 3,
            2, 1, 0, 10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11
        ]));
    } catch {
        return false;
    }
};

window.mnshor._ensureTesseractReady = function () {
    if (window.Tesseract) {
        return Promise.resolve();
    }
    if (window.mnshor._tesseractScriptPromise) {
        return window.mnshor._tesseractScriptPromise;
    }

    window.mnshor._tesseractScriptPromise = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = new URL('ocr/tesseract.min.js', document.baseURI).href;
        script.async = true;
        script.onload = () => resolve();
        script.onerror = () => {
            window.mnshor._tesseractScriptPromise = null;
            reject(new Error('Failed to load local OCR engine (ocr/tesseract.min.js).'));
        };
        document.head.appendChild(script);
    });

    return window.mnshor._tesseractScriptPromise;
};

window.mnshor._getOrCreateOcrWorker = async function (langCode) {
    await window.mnshor._ensureTesseractReady();

    const normalizedLang = (langCode && typeof langCode === 'string') ? langCode.trim() : 'ara+eng';

    if (window.mnshor._ocrWorker) {
        if (window.mnshor._ocrWorkerLang !== normalizedLang) {
            await window.mnshor._ocrWorker.reinitialize(normalizedLang);
            await window.mnshor._ocrWorker.setParameters({
                tessedit_pageseg_mode: '3',
                preserve_interword_spaces: '1'
            });
            window.mnshor._ocrWorkerLang = normalizedLang;
        }
        return window.mnshor._ocrWorker;
    }

    const hasSimd = window.mnshor._supportsWasmSimd();
    const workerPath = new URL('ocr/worker.min.js', document.baseURI).href;
    const coreFile = hasSimd
        ? 'ocr/tesseract-core-simd-lstm.wasm.js'
        : 'ocr/tesseract-core-lstm.wasm.js';
    const corePath = new URL(coreFile, document.baseURI).href;
    const langPath = new URL('ocr/', document.baseURI).href.replace(/\/$/, '');

    const worker = await window.Tesseract.createWorker(normalizedLang, 1, {
        workerPath: workerPath,
        corePath: corePath,
        langPath: langPath,
        workerBlobURL: false,
        gzip: true,
        logger: (m) => {
            const ref = window.mnshor._ocrActiveDotNetRef;
            if (ref && m && typeof m.progress === 'number') {
                const pct = Math.round(Math.max(0, Math.min(1, m.progress)) * 100);
                ref.invokeMethodAsync('OnOcrWorkerProgress', window.mnshor._ocrActivePageNum || 0, m.status || '', pct).catch(() => { });
            }
        }
    });

    await worker.setParameters({
        tessedit_pageseg_mode: '3',
        preserve_interword_spaces: '1'
    });

    window.mnshor._ocrWorker = worker;
    window.mnshor._ocrWorkerLang = normalizedLang;
    return worker;
};

window.mnshor._enhanceCanvasForOcr = function (ctx, width, height) {
    const imgData = ctx.getImageData(0, 0, width, height);
    const data = imgData.data;
    const pixelCount = width * height;
    if (pixelCount === 0) return;

    const hist = new Uint32Array(256);
    for (let i = 0; i < data.length; i += 4) {
        const lum = (77 * data[i] + 150 * data[i + 1] + 29 * data[i + 2]) >> 8;
        data[i] = lum;
        hist[lum]++;
    }

    // Find 1st percentile (ink dark floor) and 86th percentile (paper background level)
    const lowTarget = Math.floor(pixelCount * 0.01);
    const medTarget = Math.floor(pixelCount * 0.50);
    const highTarget = Math.floor(pixelCount * 0.86);

    let acc = 0;
    let pLow = 0, pMed = 200, pHigh = 245;
    let foundLow = false, foundMed = false, foundHigh = false;

    for (let v = 0; v < 256; v++) {
        acc += hist[v];
        if (!foundLow && acc >= lowTarget) { pLow = v; foundLow = true; }
        if (!foundMed && acc >= medTarget) { pMed = v; foundMed = true; }
        if (!foundHigh && acc >= highTarget) { pHigh = v; foundHigh = true; break; }
    }

    // Build lookup table: soft contrast stretch for normal light-background scans (preserves Arabic dot anti-aliasing!)
    const lut = new Uint8Array(256);
    if (pMed >= 120 && pHigh - pLow >= 25) {
        const span = Math.max(25, pHigh - pLow);
        for (let v = 0; v < 256; v++) {
            if (v <= pLow) {
                lut[v] = 0;
            } else if (v >= pHigh) {
                lut[v] = 255;
            } else {
                const norm = (v - pLow) / span;
                lut[v] = Math.min(255, Math.max(0, Math.round(Math.pow(norm, 0.92) * 255)));
            }
        }
    } else {
        for (let v = 0; v < 256; v++) lut[v] = v;
    }

    for (let i = 0; i < data.length; i += 4) {
        const g = lut[data[i]];
        data[i] = g;
        data[i + 1] = g;
        data[i + 2] = g;
        data[i + 3] = 255;
    }

    ctx.putImageData(imgData, 0, 0);
};

window.mnshor._parseOcrTsv = function (tsvText, ptPerPxX, ptPerPxY) {
    const linesMap = new Map();
    if (!tsvText || typeof tsvText !== 'string') {
        return [];
    }

    const rows = tsvText.split('\n');
    for (let i = 1; i < rows.length; i++) {
        const row = rows[i];
        if (!row) continue;

        const cols = row.split('\t');
        if (cols.length < 12) continue;

        const level = parseInt(cols[0], 10);
        if (level !== 5) continue; // Level 5 = Word

        const text = cols.slice(11).join('\t').trim();
        if (!text) continue;

        const conf = parseFloat(cols[10]);
        const pxW = parseInt(cols[8], 10);
        const pxH = parseInt(cols[9], 10);
        if (isNaN(conf) || conf < 16 || pxW < 2 || pxH < 3) continue;

        // Filter low-confidence single-character border artifacts (e.g. scanner edge '|' or '~')
        if (text.length === 1 && conf < 46 && /^[\|\~\_\`\^\\\/]$/.test(text)) {
            continue;
        }

        const blockNum = parseInt(cols[2], 10) || 0;
        const parNum = parseInt(cols[3], 10) || 0;
        const lineNum = parseInt(cols[4], 10) || 0;
        const pxLeft = parseInt(cols[6], 10) || 0;
        const pxTop = parseInt(cols[7], 10) || 0;

        const leftPt = pxLeft * ptPerPxX;
        const topPt = pxTop * ptPerPxY;
        const rightPt = (pxLeft + pxW) * ptPerPxX;
        const bottomPt = (pxTop + pxH) * ptPerPxY;
        const heightPt = Math.max(4.0, bottomPt - topPt);

        const key = `${blockNum}_${parNum}_${lineNum}`;
        let entry = linesMap.get(key);
        if (!entry) {
            entry = {
                blockNum: blockNum,
                parNum: parNum,
                lineNum: lineNum,
                leftPt: leftPt,
                topPt: topPt,
                rightPt: rightPt,
                bottomPt: bottomPt,
                confSum: 0,
                heights: [],
                words: []
            };
            linesMap.set(key, entry);
        } else {
            if (leftPt < entry.leftPt) entry.leftPt = leftPt;
            if (topPt < entry.topPt) entry.topPt = topPt;
            if (rightPt > entry.rightPt) entry.rightPt = rightPt;
            if (bottomPt > entry.bottomPt) entry.bottomPt = bottomPt;
        }

        entry.confSum += conf;
        entry.heights.push(heightPt);
        entry.words.push({
            text: text,
            leftPt: leftPt,
            topPt: topPt,
            rightPt: rightPt,
            bottomPt: bottomPt,
            confidence: conf
        });
    }

    const resultLines = [];
    for (const entry of linesMap.values()) {
        if (entry.words.length === 0) continue;

        entry.heights.sort((a, b) => a - b);
        const medianHeightPt = entry.heights[Math.floor(entry.heights.length / 2)];
        const estFontSize = Math.max(7.5, Math.min(40.0, Math.round(medianHeightPt * 0.84 * 2.0) / 2.0));

        resultLines.push({
            blockNum: entry.blockNum,
            parNum: entry.parNum,
            lineNum: entry.lineNum,
            leftPt: entry.leftPt,
            topPt: entry.topPt,
            rightPt: entry.rightPt,
            bottomPt: entry.bottomPt,
            fontSizePt: estFontSize,
            confidence: entry.confSum / entry.words.length,
            words: entry.words
        });
    }

    return resultLines;
};

window.mnshor.openPdfForOcr = async function (byteArray) {
    await window.mnshor.closePdfForOcr();
    const ok = await window.mnshor._ensurePdfJsReady();
    if (!ok) throw new Error('PDF.js engine is not initialized.');

    const loadingTask = window.pdfjsLib.getDocument({
        data: byteArray instanceof Uint8Array ? byteArray.slice(0) : new Uint8Array(byteArray),
        wasmUrl: window.mnshor.pdfWasmUrl || '_content/Mnshor.UI/js/pdfjs/wasm/'
    });
    window.mnshor._ocrPdfTask = loadingTask;
    window.mnshor._ocrPdfDoc = await loadingTask.promise;
    return window.mnshor._ocrPdfDoc.numPages;
};

window.mnshor.ocrSinglePdfPage = async function (pageNum, langCode, dotNetRef) {
    if (!window.mnshor._ocrPdfDoc) {
        throw new Error('PDF document is not open for OCR.');
    }

    window.mnshor._ocrActiveDotNetRef = dotNetRef || null;
    window.mnshor._ocrActivePageNum = pageNum;

    try {
        const page = await window.mnshor._ocrPdfDoc.getPage(pageNum);
        const baseViewport = page.getViewport({ scale: 1.0 });

        // Target ~210-240 DPI while capping max side to 2500px for mobile RAM safety
        const maxDim = Math.max(baseViewport.width, baseViewport.height, 1);
        const scale = Math.max(1.8, Math.min(3.0, 2500.0 / maxDim));
        const viewport = page.getViewport({ scale });

        const canvas = document.createElement('canvas');
        canvas.width = Math.max(1, Math.round(viewport.width));
        canvas.height = Math.max(1, Math.round(viewport.height));
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        canvas.dir = 'ltr';
        ctx.direction = 'ltr';

        ctx.fillStyle = '#FFFFFF';
        ctx.fillRect(0, 0, canvas.width, canvas.height);
        await page.render({ canvasContext: ctx, viewport }).promise;

        // Primary Engine: PaddleOCR v5 ONNX (WebGPU + WASM SIMD) with Auto-Orientation (0/90/180/270)
        if (window.mnshor.paddleOcr && typeof window.mnshor.paddleOcr.recognizeCanvas === 'function') {
            try {
                const paddleResult = await window.mnshor.paddleOcr.recognizeCanvas(
                    canvas,
                    baseViewport.width,
                    baseViewport.height,
                    langCode,
                    pageNum,
                    dotNetRef);

                if (paddleResult && Array.isArray(paddleResult.lines) && paddleResult.lines.length > 0) {
                    canvas.width = 0;
                    canvas.height = 0;
                    return paddleResult;
                }
            } catch (paddleErr) {
                console.warn('[Mnshor OCR] PaddleOCR v5 fallback to Tesseract:', paddleErr);
            }
        }

        // Automatic Fallback Engine: Tesseract.js v7 LSTM WASM
        window.mnshor._enhanceCanvasForOcr(ctx, canvas.width, canvas.height);

        const worker = await window.mnshor._getOrCreateOcrWorker(langCode);
        const { data } = await worker.recognize(canvas, {}, { text: true, tsv: true });

        const ptPerPxX = baseViewport.width / canvas.width;
        const ptPerPxY = baseViewport.height / canvas.height;
        const lines = window.mnshor._parseOcrTsv(data ? data.tsv : '', ptPerPxX, ptPerPxY);

        canvas.width = 0;
        canvas.height = 0;

        return {
            pageNumber: pageNum,
            pageWidthPt: baseViewport.width,
            pageHeightPt: baseViewport.height,
            meanConfidence: (data && typeof data.confidence === 'number') ? data.confidence : 0,
            lines: lines
        };
    } finally {
        window.mnshor._ocrActiveDotNetRef = null;
        window.mnshor._ocrActivePageNum = 0;
    }
};

window.mnshor.closePdfForOcr = async function () {
    const task = window.mnshor._ocrPdfTask;
    window.mnshor._ocrPdfTask = null;
    window.mnshor._ocrPdfDoc = null;
    if (task && typeof task.destroy === 'function') {
        try { await task.destroy(); } catch { }
    }
};

// =========================================================================
// Secure Local AI Vision Config Storage (Session-Only default or Device-Local)
// =========================================================================

window.mnshor._aiCfgKey = 'mnshor_ai_vision_cfg_v1';

window.mnshor.loadAiVisionConfig = function () {
    try {
        return sessionStorage.getItem(window.mnshor._aiCfgKey)
            || localStorage.getItem(window.mnshor._aiCfgKey)
            || '';
    } catch {
        return '';
    }
};

window.mnshor.saveAiVisionConfig = function (jsonStr, persistLocal) {
    try {
        if (persistLocal) {
            localStorage.setItem(window.mnshor._aiCfgKey, jsonStr || '');
            sessionStorage.removeItem(window.mnshor._aiCfgKey);
        } else {
            sessionStorage.setItem(window.mnshor._aiCfgKey, jsonStr || '');
            localStorage.removeItem(window.mnshor._aiCfgKey);
        }
    } catch { }
};

window.mnshor.clearAiVisionConfig = function () {
    try {
        sessionStorage.removeItem(window.mnshor._aiCfgKey);
        localStorage.removeItem(window.mnshor._aiCfgKey);
    } catch { }
};

// =========================================================
// Crop PDF Multi-Page Scrollable Workspace (Lazy Render + Draw/Move/Resize)
// =========================================================
window.mnshor._cropWorkspaceState = {};

window.mnshor.initCropWorkspace = function (containerId, dotNetRef) {
    window.mnshor.disposeCropWorkspace(containerId);
    const container = document.getElementById(containerId);
    if (!container) return;

    const minSize = 0.015;
    const renderedPages = new Set();
    const renderingPages = new Set();

    const renderPageCanvas = async (stage) => {
        if (!window.mnshor._pdfDoc) return;
        const pageNum = parseInt(stage.getAttribute('data-crop-page'), 10);
        if (!pageNum || renderedPages.has(pageNum) || renderingPages.has(pageNum)) return;
        const canvas = stage.querySelector('canvas.sign-page-canvas');
        if (!canvas) return;

        renderingPages.add(pageNum);
        try {
            const page = await window.mnshor._pdfDoc.getPage(pageNum);
            const baseViewport = page.getViewport({ scale: 1.0 });
            const targetWidth = 740;
            const scale = targetWidth / baseViewport.width;
            const viewport = page.getViewport({ scale });

            canvas.dir = 'ltr';
            canvas.width = viewport.width;
            canvas.height = viewport.height;

            const ctx = canvas.getContext('2d');
            ctx.direction = 'ltr';
            await page.render({ canvas, canvasContext: ctx, viewport }).promise;
            renderedPages.add(pageNum);
            stage.setAttribute('data-rendered', 'true');
        } catch (err) {
            console.warn('Error rendering crop page ' + pageNum + ':', err);
        } finally {
            renderingPages.delete(pageNum);
        }
    };

    const observer = new IntersectionObserver((entries) => {
        entries.forEach(entry => {
            if (entry.isIntersecting) {
                renderPageCanvas(entry.target);
                observer.unobserve(entry.target);
            }
        });
    }, { root: null, rootMargin: '500px 0px', threshold: 0.01 });

    container.querySelectorAll('.crop-stage-viewport[data-crop-page]').forEach(stage => {
        observer.observe(stage);
    });

    let active = null; // { stage, pageNum, boxEl, isTempBox, mode, pointerId, startPos, startBox, box }

    const getRelPos = (stage, clientX, clientY) => {
        const rect = stage.getBoundingClientRect();
        const w = Math.max(1, rect.width);
        const h = Math.max(1, rect.height);
        return {
            x: Math.max(0, Math.min(1, (clientX - rect.left) / w)),
            y: Math.max(0, Math.min(1, (clientY - rect.top) / h))
        };
    };

    const applyBoxStyle = (el, b) => {
        el.style.left = (b.x * 100).toFixed(3) + '%';
        el.style.top = (b.y * 100).toFixed(3) + '%';
        el.style.width = (b.w * 100).toFixed(3) + '%';
        el.style.height = (b.h * 100).toFixed(3) + '%';
    };

    const readBoxFromDom = (boxEl) => ({
        x: (parseFloat(boxEl.style.left) || 0) / 100,
        y: (parseFloat(boxEl.style.top) || 0) / 100,
        w: (parseFloat(boxEl.style.width) || 0) / 100,
        h: (parseFloat(boxEl.style.height) || 0) / 100
    });

    const onPointerDown = (e) => {
        if (e.button !== 0) return;
        const stage = e.target && e.target.closest ? e.target.closest('.crop-stage-viewport[data-crop-page]') : null;
        if (!stage) return;

        const pageNum = parseInt(stage.getAttribute('data-crop-page'), 10);
        if (!pageNum) return;

        const handleEl = e.target.closest('.crop-handle');
        const existingBox = stage.querySelector('.crop-selection-box');
        const clickedInBox = existingBox && e.target.closest('.crop-selection-box') === existingBox;
        const pos = getRelPos(stage, e.clientX, e.clientY);

        let mode;
        let boxEl = existingBox;
        let isTempBox = false;
        let startBox;

        if (handleEl && handleEl.dataset && handleEl.dataset.handle && existingBox) {
            mode = handleEl.dataset.handle;
            startBox = readBoxFromDom(existingBox);
        } else if (clickedInBox && existingBox) {
            mode = 'move';
            startBox = readBoxFromDom(existingBox);
        } else {
            mode = 'draw';
            startBox = { x: pos.x, y: pos.y, w: 0, h: 0 };
            if (!boxEl) {
                boxEl = document.createElement('div');
                boxEl.className = 'crop-selection-box is-dragging';
                stage.appendChild(boxEl);
                isTempBox = true;
            }
            applyBoxStyle(boxEl, startBox);
        }

        boxEl.classList.add('is-dragging');
        active = {
            stage,
            pageNum,
            boxEl,
            isTempBox,
            mode,
            pointerId: e.pointerId,
            startPos: pos,
            startBox,
            box: { ...startBox },
            moved: false
        };

        if (stage.setPointerCapture) {
            try { stage.setPointerCapture(e.pointerId); } catch { }
        }
        e.preventDefault();
    };

    const onPointerMove = (e) => {
        if (!active || e.pointerId !== active.pointerId) return;
        const pos = getRelPos(active.stage, e.clientX, e.clientY);
        const dx = pos.x - active.startPos.x;
        const dy = pos.y - active.startPos.y;
        const sb = active.startBox;
        active.moved = true;

        if (active.mode === 'move') {
            active.box = {
                x: Math.max(0, Math.min(1 - sb.w, sb.x + dx)),
                y: Math.max(0, Math.min(1 - sb.h, sb.y + dy)),
                w: sb.w,
                h: sb.h
            };
        } else if (active.mode === 'draw') {
            const left = Math.min(active.startPos.x, pos.x);
            const top = Math.min(active.startPos.y, pos.y);
            const width = Math.abs(pos.x - active.startPos.x);
            const height = Math.abs(pos.y - active.startPos.y);
            active.box = { x: left, y: top, w: width, h: height };
        } else {
            let x1 = sb.x;
            let y1 = sb.y;
            let x2 = sb.x + sb.w;
            let y2 = sb.y + sb.h;

            if (active.mode.includes('w')) x1 = Math.max(0, Math.min(x2 - minSize, sb.x + dx));
            if (active.mode.includes('e')) x2 = Math.min(1, Math.max(x1 + minSize, sb.x + sb.w + dx));
            if (active.mode.includes('n')) y1 = Math.max(0, Math.min(y2 - minSize, sb.y + dy));
            if (active.mode.includes('s')) y2 = Math.min(1, Math.max(y1 + minSize, sb.y + sb.h + dy));

            active.box = { x: x1, y: y1, w: x2 - x1, h: y2 - y1 };
        }

        applyBoxStyle(active.boxEl, active.box);
    };

    const finishPointer = (e) => {
        if (!active || (e && e.pointerId !== active.pointerId)) return;
        const finished = active;
        active = null;

        if (finished.stage.releasePointerCapture) {
            try { finished.stage.releasePointerCapture(finished.pointerId); } catch { }
        }
        finished.boxEl.classList.remove('is-dragging');

        if (finished.isTempBox && finished.boxEl.parentNode) {
            finished.boxEl.parentNode.removeChild(finished.boxEl);
        }

        if (finished.box.w >= minSize && finished.box.h >= minSize && dotNetRef) {
            dotNetRef.invokeMethodAsync(
                'OnCropBoxChanged',
                finished.pageNum,
                finished.box.x,
                finished.box.y,
                finished.box.w,
                finished.box.h
            ).catch(() => { });
        } else if (!finished.isTempBox) {
            // Restore previous box if accidental click outside didn't drag enough
            applyBoxStyle(finished.boxEl, finished.startBox);
        }
    };

    container.addEventListener('pointerdown', onPointerDown);
    window.addEventListener('pointermove', onPointerMove);
    window.addEventListener('pointerup', finishPointer);
    window.addEventListener('pointercancel', finishPointer);

    window.mnshor._cropWorkspaceState[containerId] = {
        cleanup: () => {
            observer.disconnect();
            container.removeEventListener('pointerdown', onPointerDown);
            window.removeEventListener('pointermove', onPointerMove);
            window.removeEventListener('pointerup', finishPointer);
            window.removeEventListener('pointercancel', finishPointer);
        }
    };
};

window.mnshor.disposeCropWorkspace = function (containerId) {
    const state = window.mnshor._cropWorkspaceState[containerId];
    if (!state) return;
    if (state.cleanup) state.cleanup();
    delete window.mnshor._cropWorkspaceState[containerId];
};

// ============================================================================
// Dedicated Touch-Friendly PDF Viewer (Mobile & Desktop)
// ============================================================================
window.mnshor._viewerPdfTask = null;
window.mnshor._viewerPdfDoc = null;

window.mnshor.openPdfForViewer = async function (byteArray) {
    await window.mnshor._ensurePdfJsReady();
    await window.mnshor.closePdfForViewer();

    const dataCopy = new Uint8Array(byteArray);
    const loadingTask = window.pdfjsLib.getDocument({
        data: dataCopy,
        wasmUrl: window.mnshor.pdfWasmUrl,
        isEvalSupported: false
    });
    window.mnshor._viewerPdfTask = loadingTask;
    const pdfDoc = await loadingTask.promise;
    window.mnshor._viewerPdfDoc = pdfDoc;
    return pdfDoc.numPages;
};

window.mnshor.renderViewerPage = async function (canvasId, pageNum, zoomScale) {
    const pdfDoc = window.mnshor._viewerPdfDoc;
    if (!pdfDoc) return false;

    const canvas = document.getElementById(canvasId);
    if (!canvas) return false;

    const safePage = Math.max(1, Math.min(pageNum, pdfDoc.numPages));
    const page = await pdfDoc.getPage(safePage);

    const parent = canvas.parentElement;
    const containerWidth = parent && parent.clientWidth > 40 ? parent.clientWidth - 24 : 360;
    const unscaledViewport = page.getViewport({ scale: 1 });
    const fitScale = containerWidth / unscaledViewport.width;
    const cssScale = Math.max(0.4, Math.min(3.0, fitScale * (zoomScale || 1)));
    const dpr = Math.min(window.devicePixelRatio || 1, 2.5);

    const viewport = page.getViewport({ scale: cssScale * dpr });
    canvas.width = Math.floor(viewport.width);
    canvas.height = Math.floor(viewport.height);
    canvas.style.width = `${Math.floor(unscaledViewport.width * cssScale)}px`;
    canvas.style.height = `${Math.floor(unscaledViewport.height * cssScale)}px`;

    const ctx = canvas.getContext('2d', { alpha: false });
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    await page.render({ canvasContext: ctx, viewport }).promise;
    return true;
};

window.mnshor.closePdfForViewer = async function () {
    if (window.mnshor._viewerPdfDoc) {
        try { await window.mnshor._viewerPdfDoc.destroy(); } catch { }
        window.mnshor._viewerPdfDoc = null;
    }
    if (window.mnshor._viewerPdfTask) {
        try { await window.mnshor._viewerPdfTask.destroy(); } catch { }
        window.mnshor._viewerPdfTask = null;
    }
};



