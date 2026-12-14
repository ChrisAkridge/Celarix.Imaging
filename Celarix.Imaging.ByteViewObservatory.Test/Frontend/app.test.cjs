const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

function createPage(length = "1048576") {
  const handlers = new Map();
  const messages = [];
  const elements = new Map();
  const drawingContext = {
    fillRect() {}, strokeRect() {}, save() {}, restore() {}, beginPath() {},
    rect() {}, clip() {}, drawImage() {}
  };

  function element(id) {
    if (!elements.has(id)) {
      elements.set(id, {
        textContent: "", value: "8", width: 512, height: 512,
        getBoundingClientRect: () => ({ left: 0, top: 0, width: 512, height: 512 }),
        getContext: () => drawingContext,
        setPointerCapture() {}, releasePointerCapture() {},
        addEventListener(type, handler) { handlers.set(id + ":" + type, handler); }
      });
    }
    return elements.get(id);
  }

  const webview = {
    postMessage(message) { messages.push(message); },
    addEventListener(type, handler) { handlers.set("webview:" + type, handler); }
  };
  const document = {
    getElementById: element,
    createElement: () => ({ width: 256, height: 256, getContext: () => drawingContext })
  };
  class Image {
    set src(value) { this.source = value; this.onload?.(); }
  }
  const window = {
    chrome: { webview },
    addEventListener(type, handler) { handlers.set("window:" + type, handler); }
  };
  const script = fs.readFileSync(
    path.join(__dirname, "../../Celarix.Imaging.ByteViewObservatory/wwwroot/app.js"),
    "utf8");
  vm.runInNewContext(script, { document, window, Image, console });
  const emit = (name, event) => handlers.get(name)(event);
  emit("webview:message", {
    data: {
      type: "host.file.loaded",
      payload: {
        sessionId: "session-1", length, pageBytes: 1048576,
        bitsPerPixel: 8, fileName: "test.bin"
      }
    }
  });
  return { messages, emit };
}

test("zooming past page resolution requests an exact tile", () => {
  const page = createPage();
  for (let i = 0; i < 7; i++) {
    page.emit("library-canvas:wheel", {
      clientX: 25, clientY: 25, deltaY: -1, preventDefault() {}
    });
  }
  const lowerTile = page.messages.find(message =>
    message.type === "page.tile.request" && message.payload.zoom === 10 &&
    message.payload.tileX === 0 && message.payload.tileY === 0);
  assert.ok(lowerTile);
  page.emit("webview:message", {
    data: {
      type: "host.tile.result", requestId: lowerTile.requestId,
      payload: {
        sessionId: "session-1", zoom: 10, bitsPerPixel: 8,
        tileX: 0, tileY: 0, pngBase64: "mock-image"
      }
    }
  });
  page.emit("library-canvas:wheel", {
    clientX: 25, clientY: 25, deltaY: -1, preventDefault() {}
  });
  const requests = page.messages.filter(message => message.type === "page.tile.request");
  assert.ok(requests.some(message => message.payload.zoom === 11));
});

test("double-clicking a page opens its scrap inspector", () => {
  const page = createPage();
  const position = { clientX: 28, clientY: 28 };
  page.emit("library-canvas:pointerdown", { ...position, pointerId: 1 });
  page.emit("library-canvas:pointerup", { ...position, pointerId: 1 });
  page.emit("library-canvas:click", position);
  page.emit("library-canvas:pointerdown", { ...position, pointerId: 1 });
  page.emit("library-canvas:pointerup", { ...position, pointerId: 1 });
  page.emit("library-canvas:click", position);
  page.emit("library-canvas:dblclick", { ...position, preventDefault() {} });

  const openings = page.messages.filter(message => message.type === "page.scrap.open");
  assert.equal(openings.length, 1);
  assert.equal(openings[0].payload.offset, "524288");
  assert.equal(openings[0].payload.bitsPerPixel, 8);
});

test("a failed tile does not immediately enter a request loop", () => {
  const page = createPage();
  const request = page.messages.find(message => message.type === "page.tile.request");
  assert.ok(request);
  page.emit("webview:message", {
    data: {
      type: "host.error", requestId: request.requestId,
      payload: { message: "read failed" }
    }
  });

  const repeats = page.messages.filter(message =>
    message.type === "page.tile.request" &&
    message.payload.zoom === request.payload.zoom &&
    message.payload.tileX === request.payload.tileX &&
    message.payload.tileY === request.payload.tileY);
  assert.equal(repeats.length, 1);
});

test("pages in the next volume row remain addressable", () => {
  const page = createPage(String(32769n * 1048576n));
  page.emit("library-canvas:dblclick", {
    clientX: 28, clientY: 300, preventDefault() {}
  });
  const opening = page.messages.find(message => message.type === "page.scrap.open");
  assert.ok(opening);
  assert.equal(BigInt(opening.payload.offset) / 1048576n, 32768n);
});
