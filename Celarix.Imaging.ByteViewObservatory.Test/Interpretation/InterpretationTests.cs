using System.Numerics;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;
using Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

namespace Celarix.Imaging.ByteViewObservatory.Test.Interpretation;

public sealed class InterpretationTests
{
    [Fact]
    public void CatalogReadsUnsignedAndSignedValues()
    {
        var context = new InterpretationContext(
            new byte[] { 0xFF, 0x80 },
            0,
            2,
            new BitAddress(0, 0),
            16);

        Assert.Equal(new BigInteger(0xFF80), context.ReadUnsigned());
        Assert.Equal(new BigInteger(-128), context.ReadSigned());
        Assert.Equal("0xFF80", InterpretationCatalog.Interpret("hex", context).Value);
    }

    [Fact]
    public void LittleEndianAppliesAfterBitGrouping()
    {
        var context = new InterpretationContext(
            new byte[] { 0x12, 0x34 },
            0,
            2,
            new BitAddress(0, 0),
            16,
            ByteOrder.LittleEndian);

        Assert.Equal(new BigInteger(0x3412), context.ReadUnsigned());
    }

    [Fact]
    public void Binary32ReportsExactDecimalAndClassification()
    {
        FloatingPointValue value = FloatingPointInterpreter.Decode(0x3F000000, 32);

        Assert.Equal(FloatingPointClass.Normal, value.Class);
        Assert.Equal("0.5", value.ExactDecimal);
        Assert.Equal(126, value.StoredExponent);
    }

    [Fact]
    public void Utf32RejectsSurrogateCodePoints()
    {
        var context = new InterpretationContext(
            new byte[] { 0x00, 0x00, 0xD8, 0x00 },
            0,
            4,
            new BitAddress(0, 0),
            32);

        InterpretationResult result = InterpretationCatalog.Interpret("utf32", context);

        Assert.False(result.IsValid);
        Assert.Contains("not a valid Unicode scalar", result.Detail);
    }

    [Fact]
    public void PaletteAndRgbMapperAreSharedServices()
    {
        RgbaColor color = ColorMapper.MapRgb([0x12, 0x34, 0x56]);

        Assert.Equal(new RgbaColor(0x12, 0x34, 0x56), color);
        Assert.Equal(new RgbaColor(0x20, 0x20, 0x20), ColorPalettes.Diagnostic.Map(0));
        Assert.Equal(255, ColorMapper.ToGrayscaleByte(0xFF, 8));
    }
}
