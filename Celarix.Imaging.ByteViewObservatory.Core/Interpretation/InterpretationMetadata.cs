namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

public enum InterpretationCategory
{
    Numeric,
    Text,
    Unicode,
    FloatingPoint,
    Color,
    Diagnostic
}

public readonly record struct InterpretationMetadata(
    string Id,
    string DisplayName,
    InterpretationCategory Category,
    int WidthBits,
    string Legend);

public readonly record struct InterpretationResult(
    InterpretationMetadata Metadata,
    string Value,
    string? Detail = null,
    bool IsValid = true)
{
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Detail) ? Value : $"{Value} — {Detail}";
}
