// =========================================================================
// Mnshor PaddleOCR v5 ONNX Engine (100% Local Browser WebGPU + WASM SIMD)
// Zero external CDN calls. Lazy-loaded & cached offline via Cache API.
// Pipeline: Smart Preprocess -> DBNet++ Det -> Auto-Orientation (0/90/180/270)
//           -> SVTR Arabic/English Rec -> Spatial PdfOcrPageResult
// =========================================================================

window.mnshor = window.mnshor || {};

window.mnshor.paddleOcr = (function () {
    const CACHE_NAME = 'mnshor-paddle-ocr-v5';
    let ortLoadedPromise = null;
    let detSession = null;
    let recSessions = {};
    let recDicts = {};

    function baseUrl(rel) {
        return new URL('ocr/paddle/' + rel, document.baseURI).href;
    }

    function reportProgress(dotNetRef, pageNum, status, pct) {
        if (dotNetRef) {
            dotNetRef.invokeMethodAsync('OnOcrWorkerProgress', pageNum || 0, status, Math.round(pct)).catch(() => { });
        }
    }

    async function fetchCachedArrayBuffer(relPath) {
        const url = baseUrl(relPath);
        if (typeof caches !== 'undefined') {
            try {
                const cache = await caches.open(CACHE_NAME);
                const cached = await cache.match(url);
                if (cached && cached.ok) {
                    return await cached.arrayBuffer();
                }
                const resp = await fetch(url);
                if (!resp.ok) throw new Error(`Failed to fetch ${relPath}: ${resp.status}`);
                await cache.put(url, resp.clone());
                return await resp.arrayBuffer();
            } catch {
                // Fall through to direct fetch if Cache API is blocked in private mode
            }
        }
        const resp = await fetch(url);
        if (!resp.ok) throw new Error(`Failed to fetch ${relPath}: ${resp.status}`);
        return await resp.arrayBuffer();
    }

    async function fetchCachedJson(relPath) {
        const buf = await fetchCachedArrayBuffer(relPath);
        return JSON.parse(new TextDecoder('utf-8').decode(buf));
    }

    function ensureOrtLoaded() {
        if (window.ort) return Promise.resolve();
        if (ortLoadedPromise) return ortLoadedPromise;

        ortLoadedPromise = new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = baseUrl('ort.webgpu.min.js');
            script.async = true;
            script.onload = () => {
                if (window.ort) {
                    window.ort.env.wasm.wasmPaths = baseUrl('');
                    // Single-threaded SIMD works reliably without COOP/COEP headers on static hosts
                    window.ort.env.wasm.numThreads = 1;
                    window.ort.env.wasm.simd = true;
                    resolve();
                } else {
                    ortLoadedPromise = null;
                    reject(new Error('ONNX Runtime Web loaded but window.ort is undefined.'));
                }
            };
            script.onerror = () => {
                ortLoadedPromise = null;
                reject(new Error('Failed to load ocr/paddle/ort.webgpu.min.js'));
            };
            document.head.appendChild(script);
        });

        return ortLoadedPromise;
    }

    async function createSession(modelBuffer) {
        const bytes = new Uint8Array(modelBuffer);
        if (typeof navigator !== 'undefined' && navigator.gpu) {
            try {
                return await window.ort.InferenceSession.create(bytes, {
                    executionProviders: ['webgpu', 'wasm'],
                    graphOptimizationLevel: 'all'
                });
            } catch {
                // Fallback cleanly to WASM SIMD
            }
        }
        return await window.ort.InferenceSession.create(bytes, {
            executionProviders: ['wasm'],
            graphOptimizationLevel: 'all'
        });
    }

    async function ensureModelsLoaded(langCode, dotNetRef, pageNum) {
        await ensureOrtLoaded();
        const recKey = (langCode === 'eng') ? 'eng' : 'ara';

        if (!detSession) {
            reportProgress(dotNetRef, pageNum, 'loading language traineddata', 20);
            const detBuf = await fetchCachedArrayBuffer('ppocrv5_det.onnx');
            detSession = await createSession(detBuf);
        }

        if (!recSessions[recKey]) {
            reportProgress(dotNetRef, pageNum, 'loading language traineddata', 60);
            const modelFile = recKey === 'eng' ? 'ppocrv5_en_rec.onnx' : 'ppocrv5_ara_rec.onnx';
            const dictFile = recKey === 'eng' ? 'ppocrv5_en_dict.json' : 'ppocrv5_ara_dict.json';
            const [recBuf, dictChars] = await Promise.all([
                fetchCachedArrayBuffer(modelFile),
                fetchCachedJson(dictFile)
            ]);
            recSessions[recKey] = await createSession(recBuf);
            // PaddleOCR CTCLabelDecode: index 0 = CTC blank, 1..N = dictChars, N+1 = space
            const tokens = [''];
            for (let i = 0; i < dictChars.length; i++) tokens.push(dictChars[i]);
            tokens.push(' ');
            recDicts[recKey] = tokens;
            reportProgress(dotNetRef, pageNum, 'loading language traineddata', 100);
        }

        return { det: detSession, rec: recSessions[recKey], dict: recDicts[recKey], isArabicModel: recKey === 'ara' };
    }

    // -------------------------------------------------------------------------
    // Image Preprocessing: Border Cleanup + Soft Contrast + Gentle Unsharp Mask
    // -------------------------------------------------------------------------

    function preprocessCanvas(canvas) {
        const w = canvas.width;
        const h = canvas.height;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        const img = ctx.getImageData(0, 0, w, h);
        const d = img.data;

        // 1. Whiten thin dark scanner borders (outer 1% margin if dark)
        const marginX = Math.max(2, Math.round(w * 0.008));
        const marginY = Math.max(2, Math.round(h * 0.008));
        for (let y = 0; y < h; y++) {
            for (let x = 0; x < w; x++) {
                if (x < marginX || x >= w - marginX || y < marginY || y >= h - marginY) {
                    const idx = (y * w + x) * 4;
                    const lum = (77 * d[idx] + 150 * d[idx + 1] + 29 * d[idx + 2]) >> 8;
                    if (lum < 110) {
                        d[idx] = 255; d[idx + 1] = 255; d[idx + 2] = 255;
                    }
                }
            }
        }

        // 2. Soft paper-white normalization (preserves color & anti-aliased strokes)
        const hist = new Uint32Array(256);
        for (let i = 0; i < d.length; i += 4) {
            hist[(77 * d[i] + 150 * d[i + 1] + 29 * d[i + 2]) >> 8]++;
        }
        const total = w * h;
        let acc = 0, pLow = 0, pMed = 200, pHigh = 250;
        let foundLow = false, foundMed = false;
        const lowT = Math.floor(total * 0.01);
        const medT = Math.floor(total * 0.50);
        const highT = Math.floor(total * 0.85);
        for (let v = 0; v < 256; v++) {
            acc += hist[v];
            if (!foundLow && acc >= lowT) { pLow = v; foundLow = true; }
            if (!foundMed && acc >= medT) { pMed = v; foundMed = true; }
            if (acc >= highT) { pHigh = v; break; }
        }

        if (pMed >= 120 && pHigh - pLow >= 30 && pHigh < 252) {
            const scale = 255.0 / Math.max(30, pHigh - pLow);
            for (let i = 0; i < d.length; i += 4) {
                d[i] = Math.min(255, Math.max(0, Math.round((d[i] - pLow) * scale)));
                d[i + 1] = Math.min(255, Math.max(0, Math.round((d[i + 1] - pLow) * scale)));
                d[i + 2] = Math.min(255, Math.max(0, Math.round((d[i + 2] - pLow) * scale)));
            }
        }

        // 3. Gentle 3x3 Unsharp Mask (sharpens 75-150 DPI low-res scans without ringing)
        const copy = new Uint8ClampedArray(d);
        const amount = 0.42;
        for (let y = 1; y < h - 1; y++) {
            const row = y * w;
            for (let x = 1; x < w - 1; x++) {
                const idx = (row + x) * 4;
                for (let c = 0; c < 3; c++) {
                    const center = copy[idx + c];
                    const avg = (
                        copy[((row - w) + x) * 4 + c] +
                        copy[((row + w) + x) * 4 + c] +
                        copy[(row + x - 1) * 4 + c] +
                        copy[(row + x + 1) * 4 + c]
                    ) * 0.25;
                    const sharpened = center + amount * (center - avg);
                    d[idx + c] = sharpened < 0 ? 0 : (sharpened > 255 ? 255 : sharpened);
                }
            }
        }

        ctx.putImageData(img, 0, 0);
    }

    function rotateCanvas(srcCanvas, degrees) {
        if (degrees === 0) return srcCanvas;
        const dst = document.createElement('canvas');
        const swap = (degrees === 90 || degrees === 270);
        dst.width = swap ? srcCanvas.height : srcCanvas.width;
        dst.height = swap ? srcCanvas.width : srcCanvas.height;
        const ctx = dst.getContext('2d', { willReadFrequently: true });
        ctx.fillStyle = '#FFFFFF';
        ctx.fillRect(0, 0, dst.width, dst.height);
        ctx.translate(dst.width / 2, dst.height / 2);
        ctx.rotate((degrees * Math.PI) / 180);
        ctx.drawImage(srcCanvas, -srcCanvas.width / 2, -srcCanvas.height / 2);
        return dst;
    }

    // -------------------------------------------------------------------------
    // Stage 1: DBNet++ Text Detection (ppocrv5_det.onnx)
    // -------------------------------------------------------------------------

    async function detectTextBoxes(canvas, detSess, maxSide = 1280) {
        const srcW = canvas.width;
        const srcH = canvas.height;
        const ratio = Math.min(1.0, maxSide / Math.max(srcW, srcH));
        const detW = Math.max(32, Math.round((srcW * ratio) / 32) * 32);
        const detH = Math.max(32, Math.round((srcH * ratio) / 32) * 32);

        const tmp = document.createElement('canvas');
        tmp.width = detW;
        tmp.height = detH;
        const tctx = tmp.getContext('2d', { willReadFrequently: true });
        tctx.drawImage(canvas, 0, 0, detW, detH);
        const rgba = tctx.getImageData(0, 0, detW, detH).data;
        tmp.width = 0; tmp.height = 0;

        // NCHW BGR normalized with ImageNet mean/std
        const area = detW * detH;
        const inputData = new Float32Array(3 * area);
        const mean0 = 0.485, mean1 = 0.456, mean2 = 0.406;
        const invStd0 = 1.0 / 0.229, invStd1 = 1.0 / 0.224, invStd2 = 1.0 / 0.225;

        for (let i = 0; i < area; i++) {
            const p = i * 4;
            const b = rgba[p + 2] / 255.0;
            const g = rgba[p + 1] / 255.0;
            const r = rgba[p] / 255.0;
            inputData[i] = (b - mean0) * invStd0;
            inputData[area + i] = (g - mean1) * invStd1;
            inputData[2 * area + i] = (r - mean2) * invStd2;
        }

        const inputTensor = new window.ort.Tensor('float32', inputData, [1, 3, detH, detW]);
        let outputTensor = null;
        try {
            const feeds = { [detSess.inputNames[0]]: inputTensor };
            const results = await detSess.run(feeds);
            outputTensor = results[detSess.outputNames[0]];
            const probMap = outputTensor.data;
            const outH = outputTensor.dims[2];
            const outW = outputTensor.dims[3];

            return extractBoxesFromProbMap(probMap, outW, outH, srcW, srcH);
        } finally {
            if (inputTensor && typeof inputTensor.dispose === 'function') inputTensor.dispose();
            if (outputTensor && typeof outputTensor.dispose === 'function') outputTensor.dispose();
        }
    }

    function extractBoxesFromProbMap(probMap, mapW, mapH, srcW, srcH) {
        const thresh = 0.30;
        const boxThresh = 0.50;
        const visited = new Uint8Array(mapW * mapH);
        const queue = new Int32Array(mapW * mapH);
        const boxes = [];
        const scaleX = srcW / mapW;
        const scaleY = srcH / mapH;

        for (let y = 0; y < mapH; y++) {
            for (let x = 0; x < mapW; x++) {
                const startIdx = y * mapW + x;
                if (visited[startIdx] || probMap[startIdx] < thresh) continue;

                let head = 0, tail = 0;
                queue[tail++] = startIdx;
                visited[startIdx] = 1;

                let minX = x, maxX = x, minY = y, maxY = y;
                let scoreSum = 0, count = 0;

                while (head < tail) {
                    const idx = queue[head++];
                    const cx = idx % mapW;
                    const cy = (idx - cx) / mapW;
                    scoreSum += probMap[idx];
                    count++;
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    if (cx + 1 < mapW) {
                        const n = idx + 1;
                        if (!visited[n] && probMap[n] >= thresh) { visited[n] = 1; queue[tail++] = n; }
                    }
                    if (cx - 1 >= 0) {
                        const n = idx - 1;
                        if (!visited[n] && probMap[n] >= thresh) { visited[n] = 1; queue[tail++] = n; }
                    }
                    if (cy + 1 < mapH) {
                        const n = idx + mapW;
                        if (!visited[n] && probMap[n] >= thresh) { visited[n] = 1; queue[tail++] = n; }
                    }
                    if (cy - 1 >= 0) {
                        const n = idx - mapW;
                        if (!visited[n] && probMap[n] >= thresh) { visited[n] = 1; queue[tail++] = n; }
                    }
                }

                const bw = maxX - minX + 1;
                const bh = maxY - minY + 1;
                if (count < 4 || bw < 3 || bh < 3) continue;
                if (scoreSum / count < boxThresh) continue;

                // DBNet unclip expansion proportional to minor axis (generous Y pad preserves Arabic dots)
                const minor = Math.min(bw, bh);
                const padX = Math.max(2, minor * 0.38);
                const padY = Math.max(2, minor * 0.36);

                const left = Math.max(0, Math.floor((minX - padX) * scaleX));
                const top = Math.max(0, Math.floor((minY - padY) * scaleY));
                const right = Math.min(srcW, Math.ceil((maxX + 1 + padX) * scaleX));
                const bottom = Math.min(srcH, Math.ceil((maxY + 1 + padY) * scaleY));

                if (right - left >= 6 && bottom - top >= 6) {
                    boxes.push({ left, top, right, bottom, width: right - left, height: bottom - top });
                }
            }
        }

        return boxes;
    }

    // -------------------------------------------------------------------------
    // Stage 2: SVTR Text Recognition (ppocrv5_ara_rec / ppocrv5_en_rec)
    // -------------------------------------------------------------------------

    function isLtrCoreChar(ch) {
        const code = ch.charCodeAt(0);
        return (code >= 0x30 && code <= 0x39) ||     // ASCII 0-9
            (code >= 0x41 && code <= 0x5A) ||        // A-Z
            (code >= 0x61 && code <= 0x7A) ||        // a-z
            (code >= 0x0660 && code <= 0x0669) ||    // Arabic-Indic ٠-٩
            (code >= 0x06F0 && code <= 0x06F9);      // Extended Arabic-Indic ۰-۹
    }

    function mirrorBracket(ch) {
        switch (ch) {
            case '(': return ')';
            case ')': return '(';
            case '[': return ']';
            case ']': return '[';
            case '{': return '}';
            case '}': return '{';
            case '«': return '»';
            case '»': return '«';
            default: return ch;
        }
    }

    function predReverseArabic(pred) {
        const tokens = [];
        let ltrBuf = '';

        function flushLtr() {
            if (!ltrBuf) return;
            // Do not keep trailing whitespace or standalone trailing punctuation glued to LTR island
            let trail = '';
            while (ltrBuf.length > 0 && !isLtrCoreChar(ltrBuf[ltrBuf.length - 1]) && ltrBuf[ltrBuf.length - 1] !== '%') {
                trail = ltrBuf[ltrBuf.length - 1] + trail;
                ltrBuf = ltrBuf.slice(0, -1);
            }
            if (ltrBuf.length > 0) {
                tokens.push(ltrBuf);
                ltrBuf = '';
            }
            for (let k = 0; k < trail.length; k++) {
                tokens.push(mirrorBracket(trail[k]));
            }
        }

        for (let i = 0; i < pred.length; i++) {
            const ch = pred[i];
            const isCore = isLtrCoreChar(ch);
            const nextIsCore = (i + 1 < pred.length) && isLtrCoreChar(pred[i + 1]);
            const isLtrJoiner = ltrBuf.length > 0 && (
                ch === '.' || ch === ',' || ch === '/' || ch === '-' ||
                ch === ':' || ch === '%' || ch === '@' || ch === '+' || ch === '$' ||
                (ch === ' ' && nextIsCore)
            );

            if (isCore || isLtrJoiner) {
                ltrBuf += ch;
            } else {
                flushLtr();
                tokens.push(mirrorBracket(ch));
            }
        }
        flushLtr();
        return tokens.reverse().join('');
    }

    function containsArabic(str) {
        for (let i = 0; i < str.length; i++) {
            const c = str.charCodeAt(i);
            if ((c >= 0x0600 && c <= 0x06FF) || (c >= 0xFB50 && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF)) {
                return true;
            }
        }
        return false;
    }

    async function recognizeSingleBox(canvas, box, recSess, dict, isArabicModel) {
        const targetH = 48;
        const aspect = box.width / Math.max(1, box.height);
        // Preserve aspect ratio without stretching short words; pad right to nearest multiple of 32 for WebGPU/WASM cache reuse
        const resizedW = Math.max(4, Math.min(1600, Math.round(targetH * aspect)));
        const targetW = Math.min(1600, Math.max(32, Math.ceil(resizedW / 32) * 32));

        const crop = document.createElement('canvas');
        crop.width = targetW;
        crop.height = targetH;
        const cctx = crop.getContext('2d', { willReadFrequently: true });
        cctx.fillStyle = '#FFFFFF';
        cctx.fillRect(0, 0, targetW, targetH);
        cctx.drawImage(canvas, box.left, box.top, box.width, box.height, 0, 0, resizedW, targetH);
        const rgba = cctx.getImageData(0, 0, targetW, targetH).data;
        crop.width = 0; crop.height = 0;

        // NCHW BGR normalized to [-1, 1]
        const area = targetW * targetH;
        const inputData = new Float32Array(3 * area);
        for (let i = 0; i < area; i++) {
            const p = i * 4;
            inputData[i] = (rgba[p + 2] / 255.0 - 0.5) * 2.0;
            inputData[area + i] = (rgba[p + 1] / 255.0 - 0.5) * 2.0;
            inputData[2 * area + i] = (rgba[p] / 255.0 - 0.5) * 2.0;
        }

        const inputTensor = new window.ort.Tensor('float32', inputData, [1, 3, targetH, targetW]);
        let outputTensor = null;
        try {
            const feeds = { [recSess.inputNames[0]]: inputTensor };
            const results = await recSess.run(feeds);
            outputTensor = results[recSess.outputNames[0]];
            const data = outputTensor.data;
            const seqLen = outputTensor.dims[1];
            const numClasses = outputTensor.dims[2];

            let rawText = '';
            let lastIdx = -1;
            let confSum = 0;
            let confCount = 0;

            for (let t = 0; t < seqLen; t++) {
                const offset = t * numClasses;
                let maxIdx = 0;
                let maxVal = data[offset];
                for (let c = 1; c < numClasses; c++) {
                    const v = data[offset + c];
                    if (v > maxVal) { maxVal = v; maxIdx = c; }
                }
                if (maxIdx !== 0 && maxIdx !== lastIdx) {
                    const tok = maxIdx < dict.length ? dict[maxIdx] : '';
                    if (tok) {
                        rawText += tok;
                        confSum += Math.max(0, Math.min(1, maxVal));
                        confCount++;
                    }
                }
                lastIdx = maxIdx;
            }

            let text = rawText.trim();
            if (isArabicModel && text && containsArabic(text)) {
                text = predReverseArabic(text);
            }

            const confidence = confCount > 0 ? (confSum / confCount) * 100.0 : 0;
            return { text, confidence };
        } finally {
            if (inputTensor && typeof inputTensor.dispose === 'function') inputTensor.dispose();
            if (outputTensor && typeof outputTensor.dispose === 'function') outputTensor.dispose();
        }
    }

    async function scoreSampleBoxes(canvas, boxes, recSess, dict, isArabicModel) {
        if (!boxes || boxes.length === 0) return 0;
        const sample = boxes
            .filter(b => b.width > b.height * 1.1)
            .sort((a, b) => (b.width * b.height) - (a.width * a.height))
            .slice(0, 5);
        if (sample.length === 0) return 0;

        let totalScore = 0;
        for (const box of sample) {
            const r = await recognizeSingleBox(canvas, box, recSess, dict, isArabicModel);
            if (r.text && r.text.length >= 2) {
                totalScore += r.confidence * Math.min(1.5, r.text.length / 4.0);
            }
        }
        return totalScore / sample.length;
    }

    // -------------------------------------------------------------------------
    // Auto-Orientation (0 / 90 / 180 / 270) + Full Page Recognition
    // -------------------------------------------------------------------------

    async function recognizeCanvas(rawCanvas, baseWidthPt, baseHeightPt, langCode, pageNum, dotNetRef) {
        const { det, rec, dict, isArabicModel } = await ensureModelsLoaded(langCode, dotNetRef, pageNum);

        // Work on a private clone so rawCanvas remains unmodified if Tesseract fallback is needed
        const workCanvas = document.createElement('canvas');
        workCanvas.width = rawCanvas.width;
        workCanvas.height = rawCanvas.height;
        workCanvas.getContext('2d', { willReadFrequently: true }).drawImage(rawCanvas, 0, 0);

        preprocessCanvas(workCanvas);
        reportProgress(dotNetRef, pageNum, 'recognizing text', 10);

        let activeCanvas = workCanvas;
        let activeWidthPt = baseWidthPt;
        let activeHeightPt = baseHeightPt;
        let boxes = await detectTextBoxes(activeCanvas, det, 1280);

        // Check if text boxes are predominantly vertical (sideways 90°/270° rotated scan!)
        const verticalCount = boxes.filter(b => b.height > b.width * 1.4).length;
        const horizontalCount = boxes.filter(b => b.width > b.height * 1.2).length;

        if (boxes.length >= 2 && verticalCount > horizontalCount) {
            // Sideways scan detected: compare 270° (CCW 90°) vs 90° (CW 90°)
            const c270 = rotateCanvas(workCanvas, 270);
            const b270 = await detectTextBoxes(c270, det, 1280);
            const s270 = await scoreSampleBoxes(c270, b270, rec, dict, isArabicModel);

            const c90 = rotateCanvas(workCanvas, 90);
            const b90 = await detectTextBoxes(c90, det, 1280);
            const s90 = await scoreSampleBoxes(c90, b90, rec, dict, isArabicModel);

            if (s270 >= s90) {
                c90.width = 0; c90.height = 0;
                activeCanvas = c270;
                boxes = b270;
            } else {
                c270.width = 0; c270.height = 0;
                activeCanvas = c90;
                boxes = b90;
            }
            // Swap page width & height so Word/HTML outputs proper Landscape orientation!
            activeWidthPt = baseHeightPt;
            activeHeightPt = baseWidthPt;
        } else if (boxes.length >= 2) {
            // Check if scan is upside-down (180°) when 0° confidence is suspiciously low
            const s0 = await scoreSampleBoxes(activeCanvas, boxes, rec, dict, isArabicModel);
            if (s0 < 52) {
                const c180 = rotateCanvas(workCanvas, 180);
                const b180 = await detectTextBoxes(c180, det, 1280);
                const s180 = await scoreSampleBoxes(c180, b180, rec, dict, isArabicModel);
                if (s180 > s0 + 12) {
                    activeCanvas = c180;
                    boxes = b180;
                } else {
                    c180.width = 0; c180.height = 0;
                }
            }
        }

        // Filter out non-text vertical noise boxes after orientation correction
        boxes = boxes.filter(b => b.width >= 6 && b.height >= 6 && b.height <= b.width * 2.5);
        boxes.sort((a, b) => (a.top - b.top) || (a.left - b.left));

        const ptPerPxX = activeWidthPt / Math.max(1, activeCanvas.width);
        const ptPerPxY = activeHeightPt / Math.max(1, activeCanvas.height);

        const recognizedBoxes = [];
        for (let i = 0; i < boxes.length; i++) {
            const box = boxes[i];
            const res = await recognizeSingleBox(activeCanvas, box, rec, dict, isArabicModel);
            if (res.text && res.confidence >= 38) {
                recognizedBoxes.push({
                    box,
                    text: res.text,
                    confidence: res.confidence
                });
            }
            if (i % 4 === 0 || i === boxes.length - 1) {
                const pct = 15 + Math.round(((i + 1) / Math.max(1, boxes.length)) * 82);
                reportProgress(dotNetRef, pageNum, 'recognizing text', pct);
            }
        }

        // Clean up temporary working & rotated canvases
        if (activeCanvas !== workCanvas) {
            activeCanvas.width = 0;
            activeCanvas.height = 0;
        }
        workCanvas.width = 0;
        workCanvas.height = 0;

        // Group recognized boxes on the same horizontal visual line into PdfOcrLine objects
        const lines = groupIntoOcrLines(recognizedBoxes, ptPerPxX, ptPerPxY);
        const meanConf = lines.length > 0
            ? lines.reduce((s, l) => s + l.confidence, 0) / lines.length
            : 0;

        return {
            pageNumber: pageNum,
            pageWidthPt: activeWidthPt,
            pageHeightPt: activeHeightPt,
            meanConfidence: meanConf,
            lines: lines
        };
    }

    function groupIntoOcrLines(items, ptPerPxX, ptPerPxY) {
        if (!items || items.length === 0) return [];
        const rows = [];

        for (const item of items) {
            const midY = (item.box.top + item.box.bottom) * 0.5;
            let matched = null;
            for (const row of rows) {
                const overlap = Math.min(row.bottom, item.box.bottom) - Math.max(row.top, item.box.top);
                const minH = Math.min(row.bottom - row.top, item.box.height);
                if (overlap >= minH * 0.45 || Math.abs(midY - (row.top + row.bottom) * 0.5) <= minH * 0.45) {
                    matched = row;
                    break;
                }
            }
            if (matched) {
                matched.items.push(item);
                if (item.box.top < matched.top) matched.top = item.box.top;
                if (item.box.bottom > matched.bottom) matched.bottom = item.box.bottom;
            } else {
                rows.push({ top: item.box.top, bottom: item.box.bottom, items: [item] });
            }
        }

        rows.sort((a, b) => a.top - b.top);

        const resultLines = [];
        for (let rIdx = 0; rIdx < rows.length; rIdx++) {
            const row = rows[rIdx];
            const rowHasArabic = row.items.some(it => containsArabic(it.text));
            // Order boxes in logical reading order (Right-to-Left for Arabic lines, Left-to-Right for English lines)
            row.items.sort((a, b) => rowHasArabic ? (b.box.left - a.box.left) : (a.box.left - b.box.left));

            const words = [];
            let minLeft = Infinity, maxRight = -Infinity, minTop = Infinity, maxBot = -Infinity;
            let confSum = 0;
            const heights = [];

            for (const it of row.items) {
                const lPt = it.box.left * ptPerPxX;
                const tPt = it.box.top * ptPerPxY;
                const rPt = it.box.right * ptPerPxX;
                const bPt = it.box.bottom * ptPerPxY;
                const hPt = Math.max(4.0, bPt - tPt);
                heights.push(hPt);
                confSum += it.confidence;

                if (lPt < minLeft) minLeft = lPt;
                if (rPt > maxRight) maxRight = rPt;
                if (tPt < minTop) minTop = tPt;
                if (bPt > maxBot) maxBot = bPt;

                // Split box text into individual words with proportional X coordinates (per-box direction!)
                const boxHasArabic = containsArabic(it.text);
                const parts = it.text.split(/\s+/).filter(Boolean);
                const totalChars = Math.max(1, parts.reduce((s, p) => s + p.length, 0) + Math.max(0, parts.length - 1));
                const boxW = Math.max(1.0, rPt - lPt);
                let cursor = 0;

                for (const word of parts) {
                    const wFracStart = cursor / totalChars;
                    const wFracEnd = (cursor + word.length) / totalChars;
                    const wLeft = boxHasArabic ? (rPt - wFracEnd * boxW) : (lPt + wFracStart * boxW);
                    const wRight = boxHasArabic ? (rPt - wFracStart * boxW) : (lPt + wFracEnd * boxW);
                    words.push({
                        text: word,
                        leftPt: Math.min(wLeft, wRight),
                        topPt: tPt,
                        rightPt: Math.max(wLeft, wRight),
                        bottomPt: bPt,
                        confidence: it.confidence
                    });
                    cursor += word.length + 1;
                }
            }

            if (words.length === 0) continue;
            heights.sort((a, b) => a - b);
            const medianH = heights[Math.floor(heights.length / 2)];
            const estFontSize = Math.max(7.5, Math.min(40.0, Math.round(medianH * 0.78 * 2.0) / 2.0));

            resultLines.push({
                blockNum: 1,
                parNum: rIdx + 1,
                lineNum: 1,
                leftPt: minLeft,
                topPt: minTop,
                rightPt: maxRight,
                bottomPt: maxBot,
                fontSizePt: estFontSize,
                confidence: confSum / row.items.length,
                words: words
            });
        }

        return resultLines;
    }

    return {
        recognizeCanvas
    };
})();
