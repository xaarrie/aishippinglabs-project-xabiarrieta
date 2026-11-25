using System.Text;

namespace DocumentConversion;

/// <summary>Builds Markdown while enforcing the shared output character limit.</summary>
internal sealed class BoundedMarkdown
{
    private readonly StringBuilder builder = new();

    /// <summary>Gets the current Markdown length in characters.</summary>
    internal int Length => builder.Length;

    /// <summary>Appends text if it fits within the remaining output budget.</summary>
    internal void Append(string value)
    {
        // Check the remaining capacity before appending so every caller shares the same limit.
        if (value.Length > DocumentConversionLimits.MaxOutputCharacters - builder.Length)
        {
            throw new DocumentConversionException(
                DocumentConversionError.LimitExceeded,
                "Markdown output exceeds the character limit.");
        }

        builder.Append(value);
    }

    /// <summary>Returns the Markdown accumulated so far.</summary>
    public override string ToString() => builder.ToString();
}
