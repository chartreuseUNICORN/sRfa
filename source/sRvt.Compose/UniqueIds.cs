using System;
using System.Globalization;

namespace sRvt.Compose;

/// <summary>What the text of a Revit <c>UniqueId</c> tells.</summary>
/// <remarks>
/// The explorer has the same rule for itself. It is not in sRvt.Model, because another add-in's older copy of that can be
/// the one Revit has loaded, and the tree would then fail for a class that copy lacks.
/// </remarks>
internal static class UniqueIds
{
    private const int GuidLength = 36;

    /// <summary>
    /// The number Revit shows as the element's id, from the key of a node. A capture does not record it for an element it
    /// read: this is the end of the <c>UniqueId</c>, which holds the id the element was made with, so in a workshared
    /// model it can differ from the id it has now. Null for a key of another form, such as that of a category.
    /// </summary>
    public static long? ElementId(string key) =>
        // A GUID, a hyphen and 8 hexadecimal digits.
        key is { Length: GuidLength + 9 } && key[GuidLength] == '-' && Guid.TryParseExact(key.Substring(0, GuidLength), "D", out _)
        && uint.TryParse(key.Substring(GuidLength + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? id : null;
}
