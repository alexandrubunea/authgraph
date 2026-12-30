using System.Globalization;
using System.Text;

namespace AuthGraph.Utils;

public static class IdentityValidator
{
    public static bool TryNormalizeExternalId(
        string? externalId,
        out string normalized)
    {
        normalized = string.Empty;

        if (externalId?.Trim() is not { Length: >= 4 and <= 256 } trimmed)
            return false;

        if (trimmed.EnumerateRunes().Any(rune => IsForbidden(rune)))
            return false;

        normalized = trimmed;
        return true;
    }

    private static bool IsForbidden(Rune rune) =>
        Rune.IsControl(rune)
        || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format
        || rune == Rune.ReplacementChar;
}