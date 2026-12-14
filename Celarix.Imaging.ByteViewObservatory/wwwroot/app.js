(function () {
  "use strict";

  const TILE_SIZE = 256;
  const TILE_CACHE_LIMIT = 50;
  const PAGE_MARGIN = 16 / TILE_SIZE;
  const LOADING_FILL = "#340745";
  const LOADING_BORDER = "#46095c";
  const PAGE_SIDE = 32 * 32;
  const PAGES_PER_VOLUME_SIDE = 32n;
  const PAGES_PER_VOLUME = PAGES_PER_VOLUME_SIDE * PAGES_PER_VOLUME_SIDE;
  const PAGES_PER_BOOKCASE = BigInt(PAGE_SIDE * PAGE_SIDE);
  const GEOMETRIES = {
    1: { width: 4096, height: 2048, pageBytes: 1048576, ternary: false },
    2: { width: 2048, height: 2048, pageBytes: 1048576, ternary: false },
    3: { width: 2048, height: 1024, pageBytes: 786432, ternary: true },
    4: { width: 2048, height: 1024, pageBytes: 1048576, ternary: false },
    6: { width: 1024, height: 1024, pageBytes: 786432, ternary: true },
    8: { width: 1024, height: 1024, pageBytes: 1048576, ternary: false },
    12: { width: 1024, height: 512, pageBytes: 786432, ternary: true },
    16: { width: 1024, height: 512, pageBytes: 1048576, ternary: false },
    24: { width: 512, height: 512, pageBytes: 786432, ternary: true },
    32: { width: 512, height: 512, pageBytes: 1048576, ternary: false },
    64: { width: 512, height: 256, pageBytes: 1048576, ternary: false },
    128: { width: 256, height: 256, pageBytes: 1048576, ternary: false },
    256: { width: 256, height: 128, pageBytes: 1048576, ternary: false }
  };

  const canvas = document.getElementById("library-canvas");
  const context = canvas.getContext("2d");
  const openFileButton = document.getElementById("open-file");
  const bitDepthSelect = document.getElementById("bit-depth");
  const byteOrderSelect = document.getElementById("byte-order");
  const fileName = document.getElementById("file-name");
  const fileLength = document.getElementById("file-length");
  const status = document.getElementById("status");
  const hoverPosition = document.getElementById("hover-position");
  const renderingCount = document.getElementById("rendering-count");

  const state = {
    sessionId: null,
    length: 0n,
    pageCount: 0n,
    bitsPerPixel: 8,
    zoom: 3,
    panX: 24,
    panY: 24,
    tiles: new Map(),
    fallbackTiles: new Map(),
    pending: new Set(),
    failedTiles: new Set(),
    requests: new Map(),
    tileError: null,
    hoverSelection: null,
    lockedSelection: null,
    requestNumber: 0,
    dragging: false,
    dragMoved: false,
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

  function pageDisplaySize() {
    const page = geometry();
    const longestSide = Math.max(page.width, page.height);
    return { width: page.width / longestSide, height: page.height / longestSide };
  }

  function pagePitchX() { return pageDisplaySize().width + PAGE_MARGIN; }
  function pagePitchY() { return pageDisplaySize().height + PAGE_MARGIN; }

  function tileKey(
    tileX,
    tileY,
    zoom = state.zoom,
    bitsPerPixel = state.bitsPerPixel,
    sessionId = state.sessionId) {
    return [sessionId || "none", bitsPerPixel, byteOrderSelect.value, zoom, tileX, tileY].join(":");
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
        const exactImage = getTile(key);
        const image = exactImage || getLoadedZoomFallback(tileX, tileY, key);
        const screenX = tileX * TILE_SIZE + state.panX;
        const screenY = tileY * TILE_SIZE + state.panY;

        if (image) {
          context.save();
          context.beginPath();
          context.rect(screenX, screenY, TILE_SIZE, TILE_SIZE);
          context.clip();
          context.imageSmoothingEnabled = false;
          context.drawImage(image, screenX, screenY, TILE_SIZE, TILE_SIZE);
          context.restore();
        }

        if (!exactImage && state.sessionId && tileCouldContainFile(tileX, tileY)) {
          requestTile(tileX, tileY);
        }
      }
    }

    drawScrapOutline();
    renderingCount.textContent = state.sessionId && state.pending.size > 0
      ? "(rendering " + state.pending.size + ")"
      : "";
    if (!state.tileError) {
      setStatus(state.sessionId ? "Library · zoom " + state.zoom : "WebView2 bridge ready");
    }
  }

  function drawScrapOutline() {
    const selection = state.lockedSelection || state.hoverSelection;
    if (!selection) {
      return;
    }

    const page = geometry();
    const pixelsPerPage = scale();
    const pageSize = pageDisplaySize();
    const pageOriginX = state.panX + selection.pageX * pagePitchX() * pixelsPerPage;
    const pageOriginY = state.panY + selection.pageY * pagePitchY() * pixelsPerPage;
    context.strokeStyle = state.lockedSelection ? "#f0caff" : "#bd8bd0";
    context.lineWidth = Math.max(1, Math.min(2, pixelsPerPage / page.width));
    const firstRow = Math.floor(selection.pagePixelStart / page.width);
    const lastRow = Math.floor((selection.pagePixelStart + selection.pagePixelCount - 1) / page.width);
    const screenY = pageOriginY + (firstRow / page.height) * pageSize.height * pixelsPerPage;
    const screenHeight = ((lastRow - firstRow + 1) / page.height) * pageSize.height * pixelsPerPage;
    context.strokeRect(pageOriginX, screenY, pageSize.width * pixelsPerPage, screenHeight);
  }

  function drawLoadingPages() {
    if (!state.sessionId || state.pageCount === 0n) {
      return;
    }

    const pixelsPerPage = scale();
    const firstPageX = Math.floor((-state.panX) / (pixelsPerPage * pagePitchX())) - 1;
    const lastPageX = Math.ceil((canvas.width - state.panX) / (pixelsPerPage * pagePitchX())) + 1;
    const firstPageY = Math.floor((-state.panY) / (pixelsPerPage * pagePitchY())) - 1;
    const lastPageY = Math.ceil((canvas.height - state.panY) / (pixelsPerPage * pagePitchY())) + 1;

    context.fillStyle = LOADING_FILL;
    context.strokeStyle = LOADING_BORDER;
    context.lineWidth = Math.min(1, pixelsPerPage);

    for (let pageY = firstPageY; pageY <= lastPageY; pageY++) {
      for (let pageX = firstPageX; pageX <= lastPageX; pageX++) {
        const pageIndex = pageIndexFor(pageX, pageY);
        if (pageIndex === null || pageIndex >= state.pageCount) {
          continue;
        }

        const pageSize = pageDisplaySize();
        const screenX = state.panX + pageX * pagePitchX() * pixelsPerPage;
        const screenY = state.panY + pageY * pagePitchY() * pixelsPerPage;
        context.fillRect(screenX, screenY, pageSize.width * pixelsPerPage, pageSize.height * pixelsPerPage);
        context.strokeRect(screenX, screenY, pageSize.width * pixelsPerPage, pageSize.height * pixelsPerPage);
      }
    }
  }

  function requestTile(tileX, tileY) {
    const key = tileKey(tileX, tileY);
    if (state.pending.has(key) || state.tiles.has(key) || state.failedTiles.has(key)) {
      return;
    }

    const requestId = "tile-" + (++state.requestNumber);
    state.pending.add(key);
    state.requests.set(requestId, key);
    post("page.tile.request", {
      tileX: tileX,
      tileY: tileY,
      zoom: state.zoom,
      bitsPerPixel: state.bitsPerPixel,
      byteOrder: byteOrderSelect.value,
      tileSize: TILE_SIZE
    }, requestId);
  }

  function getTile(key) {
    const image = state.tiles.get(key);
    if (image) {
      state.tiles.delete(key);
      state.tiles.set(key, image);
    }
    return image;
  }

  function cacheTile(key, image) {
    state.tiles.delete(key);
    state.tiles.set(key, image);
    while (state.tiles.size > TILE_CACHE_LIMIT) {
      state.tiles.delete(state.tiles.keys().next().value);
    }
  }

  function getLoadedZoomFallback(tileX, tileY, key) {
    const cachedFallback = state.fallbackTiles.get(key);
    if (cachedFallback) {
      return cachedFallback;
    }

    for (let sourceZoom = state.zoom - 1; sourceZoom >= -4; sourceZoom--) {
      const zoomDelta = state.zoom - sourceZoom;
      const tileScale = Math.pow(2, zoomDelta);
      const sourceTileX = Math.floor(tileX / tileScale);
      const sourceTileY = Math.floor(tileY / tileScale);
      const sourceKey = tileKey(sourceTileX, sourceTileY, sourceZoom);
      const sourceImage = getTile(sourceKey);
      if (!sourceImage) {
        continue;
      }

      const sourceTileSize = TILE_SIZE / tileScale;
      const sourceX = (tileX - sourceTileX * tileScale) * sourceTileSize;
      const sourceY = (tileY - sourceTileY * tileScale) * sourceTileSize;
      const derivedTile = document.createElement("canvas");
      derivedTile.width = TILE_SIZE;
      derivedTile.height = TILE_SIZE;
      const derivedContext = derivedTile.getContext("2d");
      derivedContext.imageSmoothingEnabled = true;
      derivedContext.imageSmoothingQuality = "high";
      derivedContext.drawImage(
        sourceImage,
        sourceX,
        sourceY,
        sourceTileSize,
        sourceTileSize,
        0,
        0,
        TILE_SIZE,
        TILE_SIZE);
      state.fallbackTiles.set(key, derivedTile);
      return derivedTile;
    }

    return null;
  }

  function tileCouldContainFile(tileX, tileY) {
    const pixelsPerPage = scale();
    const worldStartX = (tileX * TILE_SIZE) / pixelsPerPage;
    const worldEndX = ((tileX + 1) * TILE_SIZE) / pixelsPerPage;
    const worldStartY = (tileY * TILE_SIZE) / pixelsPerPage;
    const worldEndY = ((tileY + 1) * TILE_SIZE) / pixelsPerPage;
    const lastPageX = Math.floor((worldEndX - 1e-9) / pagePitchX());
    const lastPageY = Math.floor((worldEndY - 1e-9) / pagePitchY());
    if (lastPageX < 0 || lastPageY < 0) {
      return false;
    }

    const firstPageX = Math.max(0, Math.floor(worldStartX / pagePitchX()));
    const firstPageY = Math.max(0, Math.floor(worldStartY / pagePitchY()));
    const firstPage = pageIndexFor(firstPageX, firstPageY);
    return firstPage !== null && firstPage < state.pageCount;
  }

  function receiveTile(message) {
    const payload = message.payload || {};
    const zoom = Number(payload.zoom);
    const bitsPerPixel = Number(payload.bitsPerPixel);
    const key = (message.requestId && state.requests.get(message.requestId)) || tileKey(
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
      state.failedTiles.add(key);
      if (zoom === state.zoom && bitsPerPixel === state.bitsPerPixel) {
        state.tileError = "Tile failed: " + String(payload.errorMessage || "unknown error");
        draw();
      }
      return;
    }

    const image = new Image();
    image.onload = function () {
      if (payload.sessionId !== state.sessionId || bitsPerPixel !== state.bitsPerPixel) {
        return;
      }
      cacheTile(key, image);
      state.fallbackTiles.clear();
      state.pending.delete(key);
      draw();
    };
    image.onerror = function () {
      state.pending.delete(key);
      state.failedTiles.add(key);
      if (zoom === state.zoom && bitsPerPixel === state.bitsPerPixel) {
        state.tileError = "Tile image could not be decoded";
        draw();
      }
    };
    image.src = "data:image/png;base64," + payload.pngBase64;
  }

  function handleFileLoaded(payload) {
    state.sessionId = payload.sessionId;
    state.length = BigInt(payload.length || "0");
    state.pageCount = (state.length + BigInt(payload.pageBytes) - 1n) / BigInt(payload.pageBytes);
    state.bitsPerPixel = Number(payload.bitsPerPixel || bitDepthSelect.value);
    state.tiles.clear();
    state.fallbackTiles.clear();
    state.pending.clear();
    state.failedTiles.clear();
    state.requests.clear();
    state.tileError = null;
    state.hoverSelection = null;
    state.lockedSelection = null;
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
    state.fallbackTiles.clear();
    state.pending.clear();
    state.failedTiles.clear();
    state.requests.clear();
    state.tileError = null;
    state.hoverSelection = null;
    state.lockedSelection = null;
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

  function scrapByteLength() {
    return Math.ceil(32 * 32 * state.bitsPerPixel / 8);
  }

  function pageIndexFor(pageX, pageY) {
    if (pageX < 0 || pageY < 0 || pageY >= PAGE_SIDE) {
      return null;
    }

    const x = BigInt(pageX);
    const y = BigInt(pageY);
    const bookcaseX = x / BigInt(PAGE_SIDE);
    const bookcaseLocalX = x % BigInt(PAGE_SIDE);
    const volumeX = bookcaseLocalX / PAGES_PER_VOLUME_SIDE;
    const pageXInVolume = bookcaseLocalX % PAGES_PER_VOLUME_SIDE;
    const volumeY = y / PAGES_PER_VOLUME_SIDE;
    const pageYInVolume = y % PAGES_PER_VOLUME_SIDE;
    return bookcaseX * PAGES_PER_BOOKCASE +
      (volumeY * PAGES_PER_VOLUME_SIDE + volumeX) * PAGES_PER_VOLUME +
      pageYInVolume * PAGES_PER_VOLUME_SIDE + pageXInVolume;
  }

  function updateHover(event) {
    if (!state.sessionId) {
      state.hoverSelection = null;
      hoverPosition.textContent = "";
      return;
    }

    const selection = getSelectionAt(event);
    state.hoverSelection = selection;
    if (!selection) {
      hoverPosition.textContent = "empty";
      return;
    }

    hoverPosition.textContent = "0x" + selection.byteOffset.toString(16) + ":" +
      selection.bitIndex.toString();
  }

  function getSelectionAt(event) {
    const bounds = canvas.getBoundingClientRect();
    const x = event.clientX - bounds.left;
    const y = event.clientY - bounds.top;
    const pixelsPerPage = scale();
    const worldX = (x - state.panX) / pixelsPerPage;
    const worldY = (y - state.panY) / pixelsPerPage;
    const pageX = Math.floor(worldX / pagePitchX());
    const pageY = Math.floor(worldY / pagePitchY());
    const pageIndex = pageIndexFor(pageX, pageY);

    const pageLocalX = worldX - pageX * pagePitchX();
    const pageLocalY = worldY - pageY * pagePitchY();
    const pageSize = pageDisplaySize();
    if (pageIndex === null || pageIndex >= state.pageCount ||
        pageLocalX >= pageSize.width || pageLocalY >= pageSize.height) {
      return null;
    }

    const page = geometry();
    const localX = Math.max(0, Math.min(page.width - 1,
      Math.floor(pageLocalX / pageSize.width * page.width)));
    const localY = Math.max(0, Math.min(page.height - 1,
      Math.floor(pageLocalY / pageSize.height * page.height)));
    const bitOffset = BigInt(localY * page.width + localX) * BigInt(state.bitsPerPixel);
    const absoluteBit = pageIndex * BigInt(page.pageBytes) * 8n + bitOffset;
    const byteOffset = absoluteBit / 8n;
    if (byteOffset >= state.length) {
      return null;
    }
    const bitIndex = absoluteBit % 8n;
    const scrapLength = BigInt(scrapByteLength());
    const scrapOffset = (byteOffset / scrapLength) * scrapLength;
    const pageStart = pageIndex * BigInt(page.pageBytes);
    const pagePixelStart = Number(((scrapOffset - pageStart) * 8n) / BigInt(state.bitsPerPixel));
    const pagePixelCount = (scrapByteLength() * 8) / state.bitsPerPixel;

    return {
      pageX: pageX,
      pageY: pageY,
      pageIndex: pageIndex,
      byteOffset: byteOffset,
      bitIndex: bitIndex,
      scrapOffset: scrapOffset,
      pagePixelStart: pagePixelStart,
      pagePixelCount: pagePixelCount
    };
  }

  function toggleSelection(event) {
    const selection = getSelectionAt(event);
    if (!selection) {
      state.lockedSelection = null;
    } else if (state.lockedSelection &&
        state.lockedSelection.scrapOffset === selection.scrapOffset &&
        state.lockedSelection.byteOffset === selection.byteOffset &&
        state.lockedSelection.bitIndex === selection.bitIndex) {
      state.lockedSelection = null;
    } else {
      state.lockedSelection = selection;
    }

    draw();
  }

  function openInspector(event) {
    const selection = getSelectionAt(event) || state.lockedSelection;
    if (!selection) {
      return;
    }

    post("page.scrap.open", {
      offset: selection.scrapOffset.toString(),
      selectedByteOffset: selection.byteOffset.toString(),
      selectedBitIndex: selection.bitIndex.toString(),
      bitsPerPixel: state.bitsPerPixel,
      byteOrder: byteOrderSelect.value
    });
  }

  openFileButton.addEventListener("click", function () {
    post("page.openFile", {});
  });

  bitDepthSelect.addEventListener("change", function () {
    state.bitsPerPixel = Number(bitDepthSelect.value);
    state.tiles.clear();
    state.fallbackTiles.clear();
    state.pending.clear();
    state.failedTiles.clear();
    state.requests.clear();
    state.tileError = null;
    state.hoverSelection = null;
    state.lockedSelection = null;
    draw();
  });

  byteOrderSelect.addEventListener("change", function () {
    state.tiles.clear();
    state.fallbackTiles.clear();
    state.pending.clear();
    state.failedTiles.clear();
    state.requests.clear();
    state.tileError = null;
    draw();
  });

  canvas.addEventListener("pointerdown", function (event) {
    state.dragging = true;
    state.dragMoved = false;
    state.dragX = event.clientX;
    state.dragY = event.clientY;
    state.dragPanX = state.panX;
    state.dragPanY = state.panY;
    canvas.setPointerCapture(event.pointerId);
  });

  canvas.addEventListener("pointermove", function (event) {
    const previousScrap = state.hoverSelection && state.hoverSelection.scrapOffset;
    updateHover(event);
    if (!state.lockedSelection &&
        previousScrap !== (state.hoverSelection && state.hoverSelection.scrapOffset)) {
      draw();
    }
    if (!state.dragging) {
      return;
    }

    if (Math.abs(event.clientX - state.dragX) > 3 ||
        Math.abs(event.clientY - state.dragY) > 3) {
      state.dragMoved = true;
    }

    if (!state.dragMoved) {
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

  canvas.addEventListener("pointercancel", function (event) {
    state.dragging = false;
    canvas.releasePointerCapture(event.pointerId);
  });

  canvas.addEventListener("click", function (event) {
    if (!state.dragMoved) {
      toggleSelection(event);
    }
  });

  canvas.addEventListener("dblclick", function (event) {
    event.preventDefault();
    if (!state.dragMoved) {
      openInspector(event);
    }
  });

  canvas.addEventListener("pointerleave", function () {
    if (state.hoverSelection) {
      state.hoverSelection = null;
      hoverPosition.textContent = "";
      if (!state.lockedSelection) {
        draw();
      }
    }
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
    state.tileError = null;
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
          const key = message.requestId ? state.requests.get(message.requestId) : null;
          if (message.requestId) {
            if (key) {
              state.pending.delete(key);
              state.failedTiles.add(key);
            }
            state.requests.delete(message.requestId);
          }
          if (!message.requestId || (key && key.startsWith(
              [state.sessionId, state.bitsPerPixel, state.zoom].join(":") + ":"))) {
            state.tileError = "Error: " + String(payload.message || "Unknown error");
            draw();
          }
          break;
      }
    });
  }

  window.addEventListener("resize", resizeCanvas);
  resizeCanvas();
  post("page.ready", { protocolVersion: 1 });
}());
