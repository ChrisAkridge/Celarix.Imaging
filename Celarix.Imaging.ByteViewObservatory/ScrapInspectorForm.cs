using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;
using Celarix.Imaging.ByteViewObservatory.Core.Inspector;
using Celarix.Imaging.ByteViewObservatory.Core.Interpretation;
using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory;

internal sealed class ScrapInspectorForm : Form
{
    private readonly IByteSource source;
    private readonly ScrapDefinition definition;
    private readonly TextBox offsetTextBox;
    private readonly NearestNeighborPictureBox pictureBox;
    private readonly TextBox interpretationsTextBox;
    private readonly TextBox hexDumpTextBox;
    private readonly Label statusLabel;
    private readonly Label colorSwatch;
    private readonly ByteOrder byteOrder;
    private readonly CancellationTokenSource disposalCancellation = new();
    private ulong? initialSelectedByteOffset;
    private readonly int initialSelectedBitIndex;
    private CancellationTokenSource? loadCancellation;
    private ScrapReadResult? currentResult;
    private ulong offset;
    private int loadVersion;
    private int interpretationVersion;
    private int? hoveredByteIndex;
    private int? lockedByteIndex;
    private int lockedBitIndex;

    public ScrapInspectorForm(
        IByteSource source,
        int bitsPerPixel,
        ulong offset,
        ulong? selectedByteOffset = null,
        int selectedBitIndex = 0,
        ByteOrder byteOrder = ByteOrder.BigEndian)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        definition = ScrapDefinition.ForBitsPerPixel(bitsPerPixel);
        this.offset = offset;
        this.byteOrder = byteOrder;
        initialSelectedByteOffset = selectedByteOffset;
        initialSelectedBitIndex = Math.Clamp(selectedBitIndex, 0, 7);

        Text = "ByteView Observatory — Scrap Inspector";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(900, 700);
        MinimumSize = new Size(640, 480);

        var toolbar = new FlowLayoutPanel
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 40,
            Padding = new Padding(8, 7, 8, 5),
            WrapContents = false
        };

        toolbar.Controls.Add(new Label
        {
            AutoSize = true,
            Padding = new Padding(0, 4, 4, 0),
            Text = "Start offset"
        });

        offsetTextBox = new TextBox
        {
            Width = 180
        };
        offsetTextBox.KeyDown += OffsetTextBox_KeyDown;
        toolbar.Controls.Add(offsetTextBox);

        var reloadButton = new Button
        {
            AutoSize = true,
            Text = "Read scrap"
        };
        reloadButton.Click += (_, _) => ApplyOffset();
        toolbar.Controls.Add(reloadButton);

        var previousButton = new Button
        {
            AutoSize = true,
            Text = "Previous scrap"
        };
        previousButton.Click += (_, _) => MoveScrap(-1);
        toolbar.Controls.Add(previousButton);

        var nextButton = new Button
        {
            AutoSize = true,
            Text = "Next scrap"
        };
        nextButton.Click += (_, _) => MoveScrap(1);
        toolbar.Controls.Add(nextButton);

        statusLabel = new Label
        {
            AutoSize = true,
            Padding = new Padding(8, 4, 0, 0),
            Text = ""
        };
        toolbar.Controls.Add(statusLabel);

        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(900, 660),
            Orientation = Orientation.Horizontal,
            SplitterDistance = 470,
            Panel1MinSize = 180,
            Panel2MinSize = 140
        };

        var upperSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(900, 470),
            Orientation = Orientation.Vertical,
            SplitterDistance = 500,
            Panel1MinSize = 240,
            Panel2MinSize = 220
        };

        pictureBox = new NearestNeighborPictureBox
        {
            BackColor = Color.FromArgb(0x17, 0x17, 0x17),
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill
        };
        pictureBox.ImageOverlay += PaintImageOverlay;
        pictureBox.MouseMove += PictureBox_MouseMove;
        pictureBox.MouseLeave += PictureBox_MouseLeave;
        pictureBox.Click += PictureBox_Click;
        upperSplit.Panel1.Controls.Add(pictureBox);

        interpretationsTextBox = CreateTextBox();
        var interpretationsGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            Text = "Interpretations"
        };
        interpretationsGroup.Controls.Add(interpretationsTextBox);
        colorSwatch = new Label
        {
            BackColor = Color.Transparent,
            Dock = DockStyle.Bottom,
            Height = 28,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.Black
        };
        interpretationsGroup.Controls.Add(colorSwatch);
        upperSplit.Panel2.Controls.Add(interpretationsGroup);

        hexDumpTextBox = CreateTextBox();
        var hexGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            Text = "Hex dump"
        };
        hexGroup.Controls.Add(hexDumpTextBox);
        mainSplit.Panel1.Controls.Add(upperSplit);
        mainSplit.Panel2.Controls.Add(hexGroup);
        Controls.Add(mainSplit);
        Controls.Add(toolbar);

        FormClosed += (_, _) =>
        {
            loadCancellation?.Cancel();
            disposalCancellation.Cancel();
            pictureBox.Image?.Dispose();
            pictureBox.Image = null;
            loadCancellation?.Dispose();
            disposalCancellation.Dispose();
        };

        SetOffsetText();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = LoadScrapAsync();
    }

    private static TextBox CreateTextBox() => new()
    {
        BackColor = Color.FromArgb(0x20, 0x20, 0x20),
        BorderStyle = BorderStyle.None,
        Dock = DockStyle.Fill,
        Font = new Font("Consolas", 10F),
        ForeColor = Color.FromArgb(0xDD, 0xDD, 0xDD),
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false
    };

    private void OffsetTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        e.SuppressKeyPress = true;
        ApplyOffset();
    }

    private void ApplyOffset()
    {
        if (!TryParseOffset(offsetTextBox.Text, out ulong parsedOffset))
        {
            statusLabel.Text = "Enter a hexadecimal or decimal byte offset.";
            return;
        }

        offset = parsedOffset;
        lockedByteIndex = null;
        hoveredByteIndex = null;
        SetOffsetText();
        _ = LoadScrapAsync();
    }

    private void MoveScrap(int direction)
    {
        ulong scrapStep = (ulong)definition.ByteLength;
        if (direction < 0)
        {
            offset = offset < scrapStep ? 0 : offset - scrapStep;
        }
        else
        {
            ulong candidate = offset <= ulong.MaxValue - scrapStep
                ? offset + scrapStep
                : ulong.MaxValue;
            offset = candidate < source.Length
                ? candidate
                : GetLastScrapOffset();
        }

        lockedByteIndex = null;
        hoveredByteIndex = null;
        SetOffsetText();
        _ = LoadScrapAsync();
    }

    private ulong GetLastScrapOffset()
    {
        ulong scrapStep = (ulong)definition.ByteLength;
        return source.Length == 0
            ? 0
            : ((source.Length - 1) / scrapStep) * scrapStep;
    }

    private async Task LoadScrapAsync()
    {
        loadCancellation?.Cancel();
        loadCancellation?.Dispose();
        loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            disposalCancellation.Token);
        CancellationToken cancellationToken = loadCancellation.Token;
        int requestedVersion = ++loadVersion;
        ulong requestedOffset = offset;

        statusLabel.Text = "Reading…";
        try
        {
            ScrapReadResult result = await ScrapReader.ReadAsync(
                source,
                requestedOffset,
                definition,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (requestedVersion != loadVersion || IsDisposed)
            {
                return;
            }

            currentResult = result;
            byte[] png = ScrapPngRenderer.RenderBytes(result.Bytes, definition);
            using var stream = new MemoryStream(png);
            using var temporaryBitmap = new Bitmap(stream);
            var bitmap = new Bitmap(temporaryBitmap);
            Image? oldImage = pictureBox.Image;
            pictureBox.Image = bitmap;
            oldImage?.Dispose();

            hexDumpTextBox.Text = BuildHexDump(result);
            lockedByteIndex = GetInitialSelectedByteIndex(result);
            lockedBitIndex = lockedByteIndex is int selectedPixel
                ? selectedPixel * definition.BitsPerPixel % 8
                : 0;
            initialSelectedByteOffset = null;
            pictureBox.Invalidate();
            statusLabel.Text = result.Succeeded
                ? $"{result.BytesAvailable:N0} of {definition.ByteLength:N0} bytes read"
                : $"Read failed: {result.Error?.Message ?? "unknown error"}";

            await UpdateInterpretationsAsync(
                lockedByteIndex ?? -1,
                lockedByteIndex is not null ? lockedBitIndex : 0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!IsDisposed)
            {
                statusLabel.Text = $"Read failed: {exception.Message}";
            }
        }
    }

    private int? GetInitialSelectedByteIndex(ScrapReadResult result)
    {
        if (initialSelectedByteOffset is not ulong selectedOffset ||
            selectedOffset < result.Offset)
        {
            return null;
        }

        ulong difference = selectedOffset - result.Offset;
        ulong pixelIndex = (difference * 8UL + (ulong)initialSelectedBitIndex) /
            (ulong)definition.BitsPerPixel;
        return pixelIndex < (ulong)(definition.ByteLength * 8 / definition.BitsPerPixel)
            ? (int)pixelIndex
            : null;
    }

    private void PictureBox_MouseMove(object? sender, MouseEventArgs e)
    {
        if (!TryGetByteIndex(e.Location, out int byteIndex))
        {
            if (hoveredByteIndex is not null)
            {
                hoveredByteIndex = null;
                pictureBox.Invalidate();
            }
            if (lockedByteIndex is null)
            {
                _ = UpdateInterpretationsAsync(-1, 0);
            }
            return;
        }

        if (hoveredByteIndex == byteIndex)
        {
            return;
        }

        hoveredByteIndex = byteIndex;
        pictureBox.Invalidate();
        if (lockedByteIndex is null)
        {
            _ = UpdateInterpretationsAsync(byteIndex, 0);
        }
    }

    private void PictureBox_MouseLeave(object? sender, EventArgs e)
    {
        hoveredByteIndex = null;
        pictureBox.Invalidate();
        if (lockedByteIndex is null)
        {
            _ = UpdateInterpretationsAsync(-1, 0);
        }
    }

    private void PictureBox_Click(object? sender, EventArgs e)
    {
        if (sender is not NearestNeighborPictureBox imageBox ||
            !TryGetByteIndex(imageBox.PointToClient(Cursor.Position), out int byteIndex))
        {
            return;
        }

        if (lockedByteIndex == byteIndex)
        {
            lockedByteIndex = null;
            lockedBitIndex = 0;
        }
        else
        {
            lockedByteIndex = byteIndex;
            lockedBitIndex = 0;
        }

        pictureBox.Invalidate();
        _ = UpdateInterpretationsAsync(
            lockedByteIndex ?? hoveredByteIndex ?? -1,
            lockedByteIndex is not null ? lockedBitIndex : 0);
    }

    private bool TryGetByteIndex(Point location, out int byteIndex)
    {
        byteIndex = -1;
        RectangleF imageBounds = pictureBox.GetImageDisplayRectangle();
        if (imageBounds.Width <= 0 || imageBounds.Height <= 0 ||
            !imageBounds.Contains(location))
        {
            return false;
        }

        int x = Math.Clamp(
            (int)((location.X - imageBounds.X) / imageBounds.Width * definition.Width),
            0,
            definition.Width - 1);
        int y = Math.Clamp(
            (int)((location.Y - imageBounds.Y) / imageBounds.Height * definition.Height),
            0,
            definition.Height - 1);
        int pixelIndex = y * definition.Width + x;
        int byteIndexForPixel = pixelIndex * definition.BitsPerPixel / 8;
        byteIndex = pixelIndex;
        return pixelIndex < definition.ByteLength * 8 / definition.BitsPerPixel &&
            currentResult is not null && byteIndexForPixel < currentResult.BytesAvailable;
    }

    private void PaintImageOverlay(Graphics graphics, RectangleF imageBounds)
    {
        if (currentResult is null)
        {
            return;
        }

        if (hoveredByteIndex is int hovered && hovered != lockedByteIndex)
        {
            DrawByteOutline(graphics, imageBounds, hovered, Color.FromArgb(0xBD, 0x8B, 0xD0));
        }

        if (lockedByteIndex is int locked)
        {
            DrawByteOutline(graphics, imageBounds, locked, Color.FromArgb(0xF0, 0xCA, 0xFF));
        }
    }

    private void DrawByteOutline(
        Graphics graphics,
        RectangleF imageBounds,
        int byteIndex,
        Color color)
    {
        int x = byteIndex % definition.Width;
        int y = byteIndex / definition.Width;
        float cellWidth = imageBounds.Width / definition.Width;
        float cellHeight = imageBounds.Height / definition.Height;
        using var pen = new Pen(color, Math.Max(1F, Math.Min(cellWidth, cellHeight) / 8F));
        graphics.DrawRectangle(
            pen,
            imageBounds.X + x * cellWidth,
            imageBounds.Y + y * cellHeight,
            cellWidth,
            cellHeight);
    }

    private async Task UpdateInterpretationsAsync(int byteIndex, int bitIndex)
    {
        int requestedVersion = ++interpretationVersion;
        if (byteIndex < 0 || currentResult is null)
        {
            SetInterpretationsText("Move over a byte to inspect it, or click a byte to lock it.");
            return;
        }

        ScrapReadResult result = currentResult;
        int pixelBitOffset = byteIndex * definition.BitsPerPixel;
        ulong byteOffset = checked(result.Offset + (ulong)(pixelBitOffset / 8));
        int pixelBitIndex = pixelBitOffset % 8;
        ByteSourceFamily family = definition.ByteLength == 768
            ? ByteSourceFamily.TernaryMultiple
            : ByteSourceFamily.BinaryPowerOfTwo;
        int chunkSize = ByteSourceChunkSizes.ForFamily(family);
        ByteRangeReadResult range = await ByteRangeReader.ReadAsync(
            source,
            byteOffset,
            33,
            chunkSize,
            disposalCancellation.Token);

        if (requestedVersion != interpretationVersion || IsDisposed)
        {
            return;
        }

        if (!range.Succeeded)
        {
            SetInterpretationsText($"Read failed: {range.Error?.Message ?? "unknown error"}");
            return;
        }

        var address = new BitAddress(byteOffset, bitIndex == 0 ? pixelBitIndex : bitIndex);
        var output = new StringBuilder();
        colorSwatch.BackColor = Color.Transparent;
        colorSwatch.Text = "";
        output.AppendLine($"Byte offset: 0x{byteOffset:X}");
        output.AppendLine($"Bit offset: 0x{byteOffset:X}:{(bitIndex == 0 ? pixelBitIndex : bitIndex)}");
        output.AppendLine();

        foreach (int width in new[] { 1, 2, 4, 8, 16, 32, 64, 128, 256 })
        {
            var context = new InterpretationContext(
                range.Bytes,
                range.Offset,
                range.BytesAvailable,
                address,
                width,
                byteOrder);
            output.AppendLine($"{width}-bit interpretations:");
            AppendInterpretation(output, "unsigned", context);
            AppendInterpretation(output, "signed", context);
            AppendInterpretation(output, "hex", context);
            output.AppendLine();

            if (bitIndex == 0 && width is 16 or 32 or 64)
            {
                FloatingPointValue floating = FloatingPointInterpreter.Decode(context);
                output.AppendLine($"IEEE binary{width}:");
                output.AppendLine($"  Classification: {floating.Class}");
                output.AppendLine($"  Sign: {floating.Sign}");
                output.AppendLine($"  Stored exponent: {floating.StoredExponent}");
                output.AppendLine($"  Unbiased exponent: {floating.UnbiasedExponent}");
                output.AppendLine($"  Fraction: 0x{floating.Fraction:X}");
                output.AppendLine($"  Raw bits: 0x{floating.RawBits:X}");
                output.AppendLine($"  Normalized binary: {floating.NormalizedBinary}");
                output.AppendLine($"  Exact decimal: {floating.ExactDecimal}");
                output.AppendLine();
            }

            if (bitIndex == 0 && width == 32)
            {
                byte[] raw = context.ReadWholeBytes();
                RgbaColor rgba = PixelColorMapper.Map(raw, 32, byteOrder);
                colorSwatch.BackColor = Color.FromArgb(rgba.Alpha, rgba.Red, rgba.Green, rgba.Blue);
                colorSwatch.Text = $"{(byteOrder == ByteOrder.BigEndian ? "RGBA" : "ABGR")}: " +
                    $"#{rgba.Red:X2}{rgba.Green:X2}{rgba.Blue:X2} / α {rgba.Alpha}";
            }
        }

        try
        {
            var byteContext = new InterpretationContext(
                range.Bytes,
                range.Offset,
                range.BytesAvailable,
                address,
                Math.Max(8, definition.BitsPerPixel),
                byteOrder);
            output.AppendLine($"Byte text interpretations ({Math.Max(1, definition.BitsPerPixel / 8)} bytes):");
            AppendInterpretation(output, "ascii", byteContext);
            AppendInterpretation(output, "iso-8859-1", byteContext);
            AppendInterpretation(output, "utf8", byteContext);
            output.AppendLine();
            var rgbaContext = new InterpretationContext(
                range.Bytes,
                range.Offset,
                range.BytesAvailable,
                address,
                32,
                byteOrder);
            RgbaColor mappedColor = PixelColorMapper.Map(
                rgbaContext.ReadWholeBytes(), 32, byteOrder);
            output.AppendLine($"32-bit pixel color ({(byteOrder == ByteOrder.BigEndian ? "RGBA" : "ABGR")}): " +
                $"rgba({mappedColor.Red}, {mappedColor.Green}, {mappedColor.Blue}, {mappedColor.Alpha})");
        }
        catch (InvalidOperationException)
        {
            output.AppendLine("Byte text interpretations: unavailable for a non-byte-aligned selection.");
        }

        SetInterpretationsText(output.ToString());
    }

    private void SetInterpretationsText(string text)
    {
        int firstVisibleLine = interpretationsTextBox.IsHandleCreated
            ? SendMessage(interpretationsTextBox.Handle, EmGetFirstVisibleLine, 0, 0)
            : 0;

        interpretationsTextBox.Text = text;

        if (!interpretationsTextBox.IsHandleCreated)
        {
            return;
        }

        int currentFirstLine = SendMessage(
            interpretationsTextBox.Handle,
            EmGetFirstVisibleLine,
            0,
            0);
        SendMessage(
            interpretationsTextBox.Handle,
            EmLineScroll,
            0,
            firstVisibleLine - currentFirstLine);
    }

    private static void AppendInterpretation(
        StringBuilder output,
        string id,
        InterpretationContext context)
    {
        InterpretationResult result = InterpretationCatalog.Interpret(id, context);
        output.AppendLine($"  {result.Metadata.DisplayName}: {result}");
    }

    private string BuildHexDump(ScrapReadResult result)
    {
        var output = new StringBuilder();
        output.AppendLine($"Start offset: 0x{result.Offset:X}");
        output.AppendLine($"Bytes available: {result.BytesAvailable:N0} of {definition.ByteLength:N0}");
        output.AppendLine();

        for (int lineOffset = 0; lineOffset < result.BytesAvailable; lineOffset += 16)
        {
            int lineLength = Math.Min(16, result.BytesAvailable - lineOffset);
            output.Append($"0x{result.Offset + (ulong)lineOffset:X8}  ");
            for (int index = 0; index < 16; index++)
            {
                output.Append(index < lineLength
                    ? result.Bytes[lineOffset + index].ToString("X2", CultureInfo.InvariantCulture)
                    : "  ");
                output.Append(index == 7 ? "  " : " ");
            }

            output.Append(" ");
            for (int index = 0; index < lineLength; index++)
            {
                byte value = result.Bytes[lineOffset + index];
                output.Append(value is >= 0x20 and <= 0x7E ? (char)value : '.');
            }
            output.AppendLine();
        }

        return output.ToString();
    }

    private void SetOffsetText() =>
        offsetTextBox.Text = $"0x{offset:X}";

    private static bool TryParseOffset(string text, out ulong offset)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(
                text[2..],
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out offset);
        }

        return ulong.TryParse(
            text,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out offset);
    }

    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmLineScroll = 0x00B6;

    [DllImport("user32.dll")]
    private static extern int SendMessage(IntPtr handle, int message, int wParam, int lParam);
}

internal sealed class NearestNeighborPictureBox : PictureBox
{
    public NearestNeighborPictureBox()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer,
            true);
    }

    public event Action<Graphics, RectangleF>? ImageOverlay;

    public RectangleF GetImageDisplayRectangle()
    {
        if (Image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return RectangleF.Empty;
        }

        float scale = Math.Min(
            ClientSize.Width / (float)Image.Width,
            ClientSize.Height / (float)Image.Height);
        float width = Image.Width * scale;
        float height = Image.Height * scale;
        return new RectangleF(
            (ClientSize.Width - width) / 2F,
            (ClientSize.Height - height) / 2F,
            width,
            height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (Image is null)
        {
            return;
        }

        RectangleF imageBounds = GetImageDisplayRectangle();
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        e.Graphics.DrawImage(Image, imageBounds);
        ImageOverlay?.Invoke(e.Graphics, imageBounds);
    }
}
