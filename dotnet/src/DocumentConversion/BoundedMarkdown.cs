using System.Text;

namespace DocumentConversion;

internal sealed class BoundedMarkdown
{
    private readonly StringBuilder builder = new();
    internal int Length => builder.Length;

    internal void Append(string value)
    {
        if (value.Length > DocumentConversionLimits.MaxOutputCharacters - builder.Length)
            throw new DocumentConversionException(DocumentConversionError.LimitExceeded, "Markdown output exceeds the character limit.");
        builder.Append(value);
    }

    public override string ToString() => builder.ToString();
}
