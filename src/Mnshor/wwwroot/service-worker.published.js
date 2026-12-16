// Offline-capable PWA Service Worker for Mnshor Blazor WebAssembly (with immediate auto-update)
self.importScripts('./service-worker-assets.js');
self.addEventListener('install', event => event.waitUntil(onInstall(event)));
self.addEventListener('activate', event => event.waitUntil(onActivate(event)));
self.addEventListener('fetch', event => event.respondWith(onFetch(event)));

const cacheNamePrefix = 'mnshor-offline-cache-';
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
const offlineAssetsInclude = [/\.dll$/, /\.pdb$/, /\.wasm/, /\.html/, /\.js$/, /\.mjs$/, /\.json$/, /\.webmanifest$/, /\.css$/, /\.woff2?$/, /\.png$/, /\.jpe?g$/, /\.gif$/, /\.ico$/, /\.svg$/, /\.blat$/, /\.dat$/, /\.ttf$/, /\.otf$/];
const offlineAssetsExclude = [/^service-worker\.js$/];
const base = "/";
const baseUrl = new URL(base, self.origin);
const manifestUrlList = self.assetsManifest.assets.map(asset => new URL(asset.url, baseUrl).href);

async function onInstall(event) {
    console.info('Mnshor Service Worker: Installing offline cache', cacheName);
    const cache = await caches.open(cacheName);
    const assets = self.assetsManifest.assets
        .filter(asset => offlineAssetsInclude.some(pattern => pattern.test(asset.url)))
        .filter(asset => !offlineAssetsExclude.some(pattern => pattern.test(asset.url)))
        // Do not eagerly pre-cache bundled fonts or local OCR models so initial boot stays lean; both cache lazily on first fetch
        .filter(asset => !asset.url.startsWith('fonts/') && !asset.url.startsWith('ocr/'));

    // Cache assets safely without letting a single mismatched asset block SW activation
    await Promise.allSettled(assets.map(async asset => {
        try {
            const req = new Request(asset.url, { cache: 'no-cache' });
            const resp = await fetch(req);
            if (resp && resp.ok) {
                await cache.put(asset.url, resp);
            }
        } catch {
            // Ignore individual asset failure during install
        }
    }));

    // Immediately activate the new Service Worker so users get updates without closing all tabs
    await self.skipWaiting();
}

async function onActivate(event) {
    console.info('Mnshor Service Worker: Activating', cacheName);
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys
        .filter(key => key.startsWith(cacheNamePrefix) && key !== cacheName)
        .map(key => caches.delete(key)));

    // Take control of open clients immediately
    await self.clients.claim();
}

async function onFetch(event) {
    if (event.request.method !== 'GET') {
        return fetch(event.request);
    }

    const cache = await caches.open(cacheName);
    const shouldServeIndexHtml = event.request.mode === 'navigate'
        && !manifestUrlList.some(url => url === event.request.url);

    // Network-first for HTML navigations so online users always see the newest deployment,
    // with automatic offline fallback to cached index.html
    if (shouldServeIndexHtml || event.request.mode === 'navigate') {
        try {
            const netResp = await fetch(event.request);
            if (netResp && netResp.ok) {
                if (shouldServeIndexHtml) {
                    cache.put('index.html', netResp.clone());
                }
                return netResp;
            }
        } catch {
            // Offline: fall back to cache below
        }

        const cachedIndex = await cache.match('index.html');
        if (cachedIndex) return cachedIndex;
    }

    const cachedResponse = await cache.match(event.request);
    if (cachedResponse) {
        return cachedResponse;
    }

    // Lazily cache fonts and other static assets on first fetch
    try {
        const netResp = await fetch(event.request);
        if (netResp && netResp.ok && event.request.url.startsWith(self.origin)) {
            cache.put(event.request, netResp.clone());
        }
        return netResp;
    } catch {
        return new Response('Offline', { status: 503, statusText: 'Offline' });
    }
}
