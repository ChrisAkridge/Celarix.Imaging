(function () {
  "use strict";

  const TILE_SIZE = 256;
  const PAGE_MARGIN = 16 / TILE_SIZE;
  const PAGE_PITCH = 1 + PAGE_MARGIN;
  const LOADING_FILL = "#340745";
  const LOADING_BORDER = "#46095c";
  const PAGE_SIDE = 32 * 32;
  const PAGES_PER_BOOKCASE = BigInt(PAGE_SIDE * PAGE_SIDE);
  const GEOMETRIES = {
    1: { width: 4096, height: 2048, pageBytes: 1048576 },
    2: { width: 2048, height: 2048, pageBytes: 1048576 },
    4: { width: 2048, height: 1024, pageBytes: 1048576 },
    8: { width: 1024, height: 1024, pageBytes: 1048576 },
    16: { width: 1024, height: 512, pageBytes: 1048576 },
    32: { width: 512, height: 512, pageBytes: 1048576 },
    64: { width: 512, height: 256, pageBytes: 1048576 },
    128: { width: 256, height: 256, pageBytes: 1048576 },
    256: { width: 256, height: 128, pageBytes: 1048576 }
  };

  const canvas = document.getElementById("library-canvas");
  const context = canvas.getContext("2d");
  const openFileButton = document.getElementById("open-file");
  const bitDepthSelect = document.getElementById("bit-depth");
  const fileName = document.getElementById("file-name");
  const fileLength = document.getElementById("file-length");
  const status = document.getElementById("status");
  const hoverPosition = document.getElementById("hover-position");

  const state = {
    sessionId: null,
    length: 0n,
    pageCount: 0n,
    bitsPerPixel: 8,
    zoom: 3,
    panX: 24,
    panY: 24,
    tiles: new Map(),
    pending: new Set(),
    requests: new Map(),
    requestNumber: 0,
    dragging: false,
    dragX: 0,
    dragY: 0,
    dragPanX: 0,
    dragPanY: 0
  };

  function post(type, payload, requestId) {
    if (!window.chrome || !window.chrome.webview) {
      return;
    }

    window.chrome.webview.postMessage({
      type: type,
      requestId: requestId || null,
      payload: payload || {}
    });
  }

  function setStatus(text) {
    status.textContent = text;
  }

  function resizeCanvas() {
    const bounds = canvas.getBoundingClientRect();
    canvas.width = Math.max(1, Math.floor(bounds.width));
    canvas.height = Math.max(1, Math.floor(bounds.height));
    draw();
  }

  function scale() {
    return Math.pow(2, state.zoom);
  }

  function tileKey(
    tileX,
    tileY,
    zoom = state.zoom,
    bitsPerPixel = state.bitsPerPixel,
    sessionId = state.sessionId) {
    return [sessionId || "none", bitsPerPixel, zoom, tileX, tileY].join(":");
  }

  function draw() {
    context.fillStyle = "#171717";
    context.fillRect(0, 0, canvas.width, canvas.height);

    drawLoadingPages();

    const firstTileX = Math.floor((-state.panX) / TILE_SIZE) - 1;
    const lastTileX = Math.ceil((canvas.width - state.panX) / TILE_SIZE) + 1;
    const firstTileY = Math.floor((-state.panY) / TILE_SIZE) - 1;
    const lastTileY = Math.ceil((canvas.height - state.panY) / TILE_SIZE) + 1;

    for (let tileY = firstTileY; tileY <= lastTileY; tileY++) {
      for (let tileX = firstTileX; tileX <= lastTileX; tileX++) {
        const key = tileKey(tileX, tileY);
        const image = state.tiles.get(key) || getNativeResolutionTile(tileX, tileY, key);
        const screenX = tileX * TILE_SIZE + state.panX;
        const screenY = tileY * TILE_SIZE + state.panY;

        if (image) {
          context.drawImage(image, screenX, screenY, TILE_SIZE, TILE_SIZE);
        } else if (state.sessionId) {
          requestTile(tileX, tileY);
        }
      }
    }

    setStatus(state.sessionId ? "Library · zoom " + state.zoom : "WebView2 bridge ready");
  }

  function drawLoadingPages() {
    if (!state.sessionId || state.pageCount === 0n) {
      return;
    }

    const pixelsPerPage = scale();
    const firstPageX = Math.floor((-state.panX) / (pixelsPerPage * PAGE_PITCH)) - 1;
    const lastPageX = Math.ceil((canvas.width - state.panX) / (pixelsPerPage * PAGE_PITCH)) + 1;
    const firstPageY = Math.floor((-state.panY) / (pixelsPerPage * PAGE_PITCH)) - 1;
    const lastPageY = Math.ceil((canvas.height - state.panY) / (pixelsPerPage * PAGE_PITCH)) + 1;

    context.fillStyle = LOADING_FILL;
    context.strokeStyle = LOADING_BORDER;
    context.lineWidth = Math.min(1, pixelsPerPage);

    for (let pageY = firstPageY; pageY <= lastPageY; pageY++) {
      for (let pageX = firstPageX; pageX <= lastPageX; pageX++) {
        const pageIndex = pageIndexFor(pageX, pageY);
        if (pageIndex === null || pageIndex >= state.pageCount) {
          continue;
        }

        const screenX = state.panX + pageX * PAGE_PITCH * pixelsPerPage;
        const screenY = state.panY + pageY * PAGE_PITCH * pixelsPerPage;
        context.fillRect(screenX, screenY, pixelsPerPage, pixelsPerPage);
        context.strokeRect(screenX, screenY, pixelsPerPage, pixelsPerPage);
      }
    }
  }

  function requestTile(tileX, tileY) {
    const request = getBackendTileRequest(tileX, tileY);
    if (state.pending.has(request.key)) {
      return;
    }

    const requestId = "tile-" + (++state.requestNumber);
    state.pending.add(request.key);
    state.requests.set(requestId, request.key);
    post("page.tile.request", {
      tileX: request.tileX,
      tileY: request.tileY,
      zoom: request.zoom,
      bitsPerPixel: state.bitsPerPixel,
      tileSize: TILE_SIZE
    }, requestId);
  }

  function getBackendTileRequest(tileX, tileY) {
    const nativeZoom = getNativeResolutionZoom();
    if (state.zoom <= nativeZoom) {
      return {
        tileX: tileX,
        tileY: tileY,
        zoom: state.zoom,
        key: tileKey(tileX, tileY)
      };
    }

    const zoomDelta = state.zoom - nativeZoom;
    const tileScale = Math.pow(2, zoomDelta);
    const nativeTileX = Math.floor(tileX / tileScale);
    const nativeTileY = Math.floor(tileY / tileScale);
    return {
      tileX: nativeTileX,
      tileY: nativeTileY,
      zoom: nativeZoom,
      key: tileKey(nativeTileX, nativeTileY, nativeZoom)
    };
  }

  function getNativeResolutionZoom() {
    const page = geometry();
    return Math.ceil(Math.log2(Math.max(page.width, page.height)));
  }

  function getNativeResolutionTile(tileX, tileY, key) {
    const nativeZoom = getNativeResolutionZoom();
    if (state.zoom <= nativeZoom) {
      return null;
    }

    const zoomDelta = state.zoom - nativeZoom;
    const tileScale = Math.pow(2, zoomDelta);
    const nativeTileX = Math.floor(tileX / tileScale);
    const nativeTileY = Math.floor(tileY / tileScale);
    const nativeKey = tileKey(nativeTileX, nativeTileY, nativeZoom);
    const nativeImage = state.tiles.get(nativeKey);
    if (!nativeImage) {
      return null;
    }

    const sourceTileSize = TILE_SIZE / tileScale;
    const sourceX = (tileX - nativeTileX * tileScale) * sourceTileSize;
    const sourceY = (tileY - nativeTileY * tileScale) * sourceTileSize;
    const derivedTile = document.createElement("canvas");
    derivedTile.width = TILE_SIZE;
    derivedTile.height = TILE_SIZE;
    const derivedContext = derivedTile.getContext("2d");
    derivedContext.imageSmoothingEnabled = false;
    derivedContext.drawImage(
      nativeImage,
      sourceX,
      sourceY,
      sourceTileSize,
      sourceTileSize,
      0,
      0,
      TILE_SIZE,
      TILE_SIZE);
    state.tiles.set(key, derivedTile);
    return derivedTile;
  }

  function receiveTile(message) {
    const payload = message.payload || {};
    const zoom = Number(payload.zoom);
    const bitsPerPixel = Number(payload.bitsPerPixel);
    const key = tileKey(
      payload.tileX,
      payload.tileY,
      zoom,
      bitsPerPixel,
      payload.sessionId);
    state.pending.delete(key);
    if (message.requestId) {
      state.requests.delete(message.requestId);
    }

    if (payload.sessionId !== state.sessionId) {
      return;
    }

    if (!payload.pngBase64) {
      if (zoom === state.zoom && bitsPerPixel === state.bitsPerPixel) {
        setStatus("Tile failed: " + String(payload.errorMessage || "unknown error"));
        draw();
      }
      return;
    }

    const image = new Image();
    image.onload = function () {
      state.tiles.set(key, image);
      state.pending.delete(key);
      draw();
    };
    image.onerror = function () {
      state.pending.delete(key);
      setStatus("Tile image could not be decoded");
      draw();
    };
    image.src = "data:image/png;base64," + payload.pngBase64;
  }

  function handleFileLoaded(payload) {
    state.sessionId = payload.sessionId;
    state.length = BigInt(payload.length || "0");
    state.pageCount = (state.length + BigInt(payload.pageBytes) - 1n) / BigInt(payload.pageBytes);
    state.bitsPerPixel = Number(payload.bitsPerPixel || bitDepthSelect.value);
    state.tiles.clear();
    state.pending.clear();
    state.requests.clear();
    state.panX = 24;
    state.panY = 24;
    bitDepthSelect.value = String(state.bitsPerPixel);
    fileName.textContent = payload.fileName || "Unnamed file";
    fileLength.textContent = "(" + formatLength(state.length) + ")";
    draw();
  }

  function handleNoFile() {
    state.sessionId = null;
    state.length = 0n;
    state.pageCount = 0n;
    state.tiles.clear();
    state.pending.clear();
    state.requests.clear();
    fileName.textContent = "No file opened";
    fileLength.textContent = "";
    hoverPosition.textContent = "";
    draw();
  }

  function formatLength(length) {
    const units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
    let value = Number(length);
    let unit = 0;
    while (value >= 1024 && unit < units.length - 1) {
      value /= 1024;
      unit++;
    }
    return value.toFixed(unit === 0 ? 0 : 2) + " " + units[unit];
  }

  function geometry() {
    return GEOMETRIES[state.bitsPerPixel];
  }

  function pageIndexFor(pageX, pageY) {
    if (pageX < 0 || pageY < 0 || pageY >= PAGE_SIDE) {
      return null;
    }

    const x = BigInt(pageX);
    const y = BigInt(pageY);
    return (x / BigInt(PAGE_SIDE)) * PAGES_PER_BOOKCASE +
      y * BigInt(PAGE_SIDE) +
      (x % BigInt(PAGE_SIDE));
  }

  function updateHover(event) {
    if (!state.sessionId) {
      hoverPosition.textContent = "";
      return;
    }

    const bounds = canvas.getBoundingClientRect();
    const x = event.clientX - bounds.left;
    const y = event.clientY - bounds.top;
    const pixelsPerPage = scale();
    const worldX = (x - state.panX) / pixelsPerPage;
    const worldY = (y - state.panY) / pixelsPerPage;
    const pageX = Math.floor(worldX / PAGE_PITCH);
    const pageY = Math.floor(worldY / PAGE_PITCH);
    const pageIndex = pageIndexFor(pageX, pageY);

    const pageLocalX = worldX - pageX * PAGE_PITCH;
    const pageLocalY = worldY - pageY * PAGE_PITCH;
    if (pageIndex === null || pageIndex >= state.pageCount ||
        pageLocalX >= 1 || pageLocalY >= 1) {
      hoverPosition.textContent = "empty";
      return;
    }

    const page = geometry();
    const localX = Math.max(0, Math.min(page.width - 1,
      Math.floor(pageLocalX * page.width)));
    const localY = Math.max(0, Math.min(page.height - 1,
      Math.floor(pageLocalY * page.height)));
    const bitOffset = BigInt(localY * page.width + localX) * BigInt(state.bitsPerPixel);
    const absoluteBit = pageIndex * BigInt(page.pageBytes) * 8n + bitOffset;
    const byteOffset = absoluteBit / 8n;
    const bitIndex = absoluteBit % 8n;

    hoverPosition.textContent = "0x" + byteOffset.toString(16) + ":" + bitIndex.toString();
  }

  openFileButton.addEventListener("click", function () {
    post("page.openFile", {});
  });

  bitDepthSelect.addEventListener("change", function () {
    state.bitsPerPixel = Number(bitDepthSelect.value);
    state.tiles.clear();
    state.pending.clear();
    state.requests.clear();
    draw();
  });

  canvas.addEventListener("pointerdown", function (event) {
    state.dragging = true;
    state.dragX = event.clientX;
    state.dragY = event.clientY;
    state.dragPanX = state.panX;
    state.dragPanY = state.panY;
    canvas.setPointerCapture(event.pointerId);
  });

  canvas.addEventListener("pointermove", function (event) {
    updateHover(event);
    if (!state.dragging) {
      return;
    }

    state.panX = state.dragPanX + event.clientX - state.dragX;
    state.panY = state.dragPanY + event.clientY - state.dragY;
    draw();
  });

  canvas.addEventListener("pointerup", function (event) {
    state.dragging = false;
    canvas.releasePointerCapture(event.pointerId);
  });

  canvas.addEventListener("wheel", function (event) {
    event.preventDefault();
    const bounds = canvas.getBoundingClientRect();
    const mouseX = event.clientX - bounds.left;
    const mouseY = event.clientY - bounds.top;
    const oldScale = scale();
    const worldX = (mouseX - state.panX) / oldScale;
    const worldY = (mouseY - state.panY) / oldScale;
    state.zoom = Math.max(-4, Math.min(12, state.zoom + (event.deltaY < 0 ? 1 : -1)));
    const newScale = scale();
    state.panX = mouseX - worldX * newScale;
    state.panY = mouseY - worldY * newScale;
    draw();
  }, { passive: false });

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", function (event) {
      const message = event.data || {};
      const payload = message.payload || {};

      switch (message.type) {
        case "host.hello":
          setStatus("WebView2 bridge ready");
          break;
        case "host.file.loaded":
          handleFileLoaded(payload);
          break;
        case "host.file.none":
          handleNoFile();
          break;
        case "host.tile.result":
          receiveTile(message);
          break;
        case "host.error":
          if (message.requestId) {
            const key = state.requests.get(message.requestId);
            if (key) {
              state.pending.delete(key);
            }
            state.requests.delete(message.requestId);
          }
          setStatus("Error: " + String(payload.message || "Unknown error"));
          draw();
          break;
      }
    });
  }

  window.addEventListener("resize", resizeCanvas);
  resizeCanvas();
  post("page.ready", { protocolVersion: 1 });
}());
