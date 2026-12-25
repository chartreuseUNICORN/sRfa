// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Globalization;

namespace sRvt.Identity;

/// <summary>What the text of a Revit <c>UniqueId</c> tells.</summary>
public static class UniqueIds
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
