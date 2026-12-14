using System;
using System.Drawing;
using System.IO;
using System.Text.Json;
using Celarix.Imaging.ByteViewObservatory.Core.Geometry;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;
using Celarix.Imaging.ByteViewObservatory.Core.Inspector;
using Celarix.Imaging.ByteViewObservatory.Core.Library;
using Celarix.Imaging.ByteViewObservatory.Core.Sources;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Celarix.Imaging.ByteViewObservatory;

internal sealed class MainForm : Form
{
    private readonly WebView2 webView;
    private WebViewBridge? bridge;
    private PhysicalFileByteSource? activeSource;
    private LibraryTileRenderer? tileRenderer;
    private string? sourceSessionId;

    public MainForm()
    {
        Text = "ByteView Observatory";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1200, 800);

        webView = new WebView2
        {
            Dock = DockStyle.Fill
        };

        Controls.Add(webView);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        try
        {
            await webView.EnsureCoreWebView2Async();

            string webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "byteview.local",
                webRoot,
                CoreWebView2HostResourceAccessKind.DenyCors);

            bridge = new WebViewBridge(webView.CoreWebView2);
            bridge.MessageReceived += Bridge_MessageReceived;

            webView.Source = new Uri("https://byteview.local/index.html");
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"ByteView Observatory could not initialize its WebView2 surface.\n\n{exception.Message}",
                "ByteView Observatory",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && bridge is not null)
        {
            bridge.MessageReceived -= Bridge_MessageReceived;
            bridge.Dispose();
            bridge = null;
        }

        base.Dispose(disposing);
    }

    private void Bridge_MessageReceived(object? sender, WebViewMessage message)
    {
        switch (message.Type)
        {
            case "page.ready":
                bridge?.SendHello();
                if (activeSource is null || sourceSessionId is null)
                {
                    bridge?.SendNoFile();
                }
                else
                {
                    bridge?.SendFileLoaded(sourceSessionId,
                        Path.GetFileName(activeSource.Snapshot.Identifier ?? "") ?? "Unnamed file",
                        activeSource.Length, 8);
                }
                break;
            case "page.openFile":
                OpenFile();
                break;
            case "page.tile.request":
                _ = RenderTileAsync(message);
                break;
            case "page.scrap.open":
                OpenScrapInspector(message);
                break;
        }
    }

    private void OpenScrapInspector(WebViewMessage message)
    {
        if (activeSource is null)
        {
            bridge?.SendError("A scrap cannot be inspected before a file is opened.", message.RequestId);
            return;
        }

        try
        {
            JsonElement payload = message.Payload;
            string offsetText = payload.GetProperty("offset").GetString() ?? "0";
            if (!TryParseUnsignedOffset(offsetText, out ulong offset))
            {
                bridge?.SendError("The scrap offset was invalid.", message.RequestId);
                return;
            }

            int bitsPerPixel = payload.TryGetProperty("bitsPerPixel", out JsonElement bitsElement)
                ? bitsElement.GetInt32()
                : 8;
            ulong? selectedByteOffset = null;
            if (payload.TryGetProperty("selectedByteOffset", out JsonElement selectedOffsetElement) &&
                selectedOffsetElement.ValueKind == JsonValueKind.String &&
                TryParseUnsignedOffset(selectedOffsetElement.GetString() ?? "", out ulong selectedOffset))
            {
                selectedByteOffset = selectedOffset;
            }

            int selectedBitIndex = 0;
            if (payload.TryGetProperty("selectedBitIndex", out JsonElement selectedBitElement) &&
                selectedBitElement.ValueKind == JsonValueKind.String)
            {
                _ = int.TryParse(selectedBitElement.GetString(), out selectedBitIndex);
            }

            var inspector = new ScrapInspectorForm(
                activeSource,
                bitsPerPixel,
                offset,
                selectedByteOffset,
                selectedBitIndex,
                payload.TryGetProperty("byteOrder", out JsonElement inspectorByteOrder) &&
                    string.Equals(inspectorByteOrder.GetString(), "little", StringComparison.OrdinalIgnoreCase)
                        ? ByteOrder.LittleEndian
                        : ByteOrder.BigEndian);
            inspector.Show(this);
            inspector.BringToFront();
            inspector.Activate();
        }
        catch (Exception exception)
        {
            bridge?.SendError($"The scrap inspector could not be opened: {exception.Message}", message.RequestId);
        }
    }

    private void OpenFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Open file in ByteView Observatory",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var source = new PhysicalFileByteSource(dialog.FileName);
            var renderer = new LibraryTileRenderer(source);

            activeSource = source;
            tileRenderer = renderer;
            sourceSessionId = Guid.NewGuid().ToString("N");
            bridge?.SendFileLoaded(sourceSessionId, Path.GetFileName(dialog.FileName), source.Length, 8);
        }
        catch (Exception exception)
        {
            bridge?.SendError($"The file could not be opened: {exception.Message}");
        }
    }

    private async Task RenderTileAsync(WebViewMessage message)
    {
        if (message.RequestId is null || tileRenderer is null || sourceSessionId is null)
        {
            bridge?.SendError("A tile was requested before a file was opened.", message.RequestId);
            return;
        }

        try
        {
            JsonElement payload = message.Payload;
            long tileX = payload.GetProperty("tileX").GetInt64();
            long tileY = payload.GetProperty("tileY").GetInt64();
            int zoom = payload.GetProperty("zoom").GetInt32();
            int bitsPerPixel = payload.GetProperty("bitsPerPixel").GetInt32();
            int tileSize = payload.TryGetProperty("tileSize", out JsonElement tileSizeElement)
                ? tileSizeElement.GetInt32()
                : LibraryTileRenderer.DefaultTileSize;
            ByteOrder byteOrder = payload.TryGetProperty("byteOrder", out JsonElement byteOrderElement) &&
                string.Equals(byteOrderElement.GetString(), "little", StringComparison.OrdinalIgnoreCase)
                    ? ByteOrder.LittleEndian
                    : ByteOrder.BigEndian;

            string sessionId = sourceSessionId;
            LibraryTileRenderer renderer = tileRenderer;
            bridge?.SendTilePending(sessionId, message.RequestId, tileX, tileY, zoom, bitsPerPixel);

            LibraryTileRequest request = new(
                tileX,
                tileY,
                zoom,
                bitsPerPixel,
                tileSize,
                byteOrder);
            LibraryTileResult result = await Task.Run(
                () => renderer.RenderAsync(request)).ConfigureAwait(true);

            bridge?.SendTileResult(
                sessionId,
                message.RequestId,
                tileX,
                tileY,
                zoom,
                bitsPerPixel,
                result.Status.ToString().ToLowerInvariant(),
                result.PngBytes,
                result.ErrorMessage);
        }
        catch (Exception exception)
        {
            bridge?.SendError($"The tile could not be rendered: {exception.Message}", message.RequestId);
        }
    }

    private static bool TryParseUnsignedOffset(string text, out ulong offset)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(
                text[2..],
                System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture,
                out offset);
        }

        return ulong.TryParse(
            text,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out offset);
    }
}
