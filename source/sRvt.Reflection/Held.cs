// sRvt: not part of upstream LookupEngine.
using System.Collections;

namespace sRvt.Reflection;

/// <summary>
/// Calls into a native library whose managed objects free their native part in a finalizer, as
/// Revit's do.
/// </summary>
/// <remarks>
/// The garbage collector may take an object as soon as no code after the call uses it, also while the
/// native call it was passed to, or made on, is still running. Revit does not prevent that. Measured in
/// Revit 2024, with another thread allocating: <c>GeometryElement.GetTransformed</c> with a transform
/// that nothing else held gave an unmoved copy, without an exception, in 8 of 130,986 calls, and in none
/// of 129,441 when the transform was held. So an object is held here until the call has returned.
/// Where one method makes many calls on an object, it ends with <see cref="GC.KeepAlive"/> instead.
/// Not needed for <c>XYZ</c>, <c>UV</c> and <c>ElementId</c>, which have no finalizer.
/// </remarks>
public static class Held
{
    /// <summary>One call on an object. An object that the call itself makes on the way is not held, so use one for each step.</summary>
    public static TResult Call<T, TResult>(T target, Func<T, TResult> call)
    {
        var result = call(target);
        GC.KeepAlive(target);
        return result;
    }

    /// <summary>All items of a collection, read at once.</summary>
    public static List<T> Items<T>(IEnumerable source)
    {
        var items = new List<T>();
        foreach (T item in source)
            items.Add(item);
        GC.KeepAlive(source);
        return items;
    }
}
