// sRvt: not part of upstream LookupEngine. Creation and configuration routes of docs/RECONSTRUCTION-PLAN.md.
using System.Reflection;
using System.Runtime.ExceptionServices;
using sRvt.Serialization;

namespace sRvt.Reflection.Binding;

/// <summary>
/// Creates an object inside a document and sets its recorded members, by finding the methods for it
/// through reflection. It knows no type.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ObjectBinder"/> cannot do this: it creates with one candidate after another and keeps the
/// first that reads back the same. In a document each attempt would leave an object behind, and a new
/// element never reads back the same, because it has an id of its own. So here the one factory is
/// chosen before anything is called, and the caller reads the result back.
/// </para>
/// <para>
/// <b>Factory.</b> A public static method that the type itself declares, that takes the document first
/// and returns the type, and <b>whose name is <c>Create</c> followed by any ending of the type's name,
/// or by nothing</b>. So <c>ViewSection.CreateSection</c> is one, and <c>ViewSection.CreateDetail</c>,
/// <c>ViewSheet.CreatePlaceholder</c> and <c>LinePatternElement.GetLinePatternElementByName</c> are not:
/// they make another kind of object, or find one.
/// </para>
/// <para>
/// For the classes in the support table of sRvt.Compose, that selects in the Revit 2024 reference
/// assembly: <c>Create</c> of Level, ParameterFilterElement (with and without rules), ViewPlan,
/// ViewDrafting and ViewSheet; <c>CreateSection</c> of ViewSection; <c>CreateSchedule</c> of
/// ViewSchedule (with and without an area scheme). It selects nothing for Category, GraphicsStyle,
/// ProjectInfo, Phase, DesignOption, View3D and View. Only Level and ParameterFilterElement have a
/// member for every parameter; the views need an argument that no member has the name of, so they fail
/// with that reason.
/// </para>
/// <para>
/// <b>Arguments.</b> Each other parameter takes the recorded member with its name, ignoring case and a
/// <c>Get</c> or <c>Is</c> prefix, or else its default value. The factory that uses the most members
/// wins, then the one with the fewest defaults. If two are still equal, nothing is created, because a
/// guess could make the wrong object.
/// </para>
/// <para>
/// <b>Nothing is dropped.</b> If a recorded member has the name of a parameter but cannot become its
/// argument, a factory that does without it is not used instead: a filter without its rules selects
/// other elements. A member recorded as null is different. The object had nothing there, so a factory
/// without that parameter is the right one, and null is never passed.
/// </para>
/// </remarks>
public sealed class ElementBinder
{
    private readonly Type _document;
    private readonly ObjectBinder _values;

    /// <param name="document">The type of the first parameter of every factory.</param>
    /// <param name="values">Turns recorded values into arguments.</param>
    public ElementBinder(Type document, ObjectBinder values)
    {
        _document = document;
        _values = values;
    }

    /// <summary>Creates a <paramref name="type"/> in <paramref name="document"/>. Throws what the factory throws.</summary>
    /// <exception cref="NotSupportedException">No factory can be called with these members, or several equally well.</exception>
    public object Create(Type type, object document, IReadOnlyDictionary<string, ValueNode> members)
    {
        var problems = new List<string>();
        var unusable = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var routes = Factories(type, _document)
            .Select(m => Plan(m, document, members, problems, unusable))
            .OfType<Route>()
            .OrderByDescending(r => r.Members.Count).ThenBy(r => r.Defaults).ThenBy(r => r.Text, StringComparer.Ordinal)
            .ToList();

        // Not those the chosen factory takes after all, as another type than the factory that could not.
        var dropped = unusable.Where(u => routes.Count == 0 || !routes[0].Members.Contains(u.Key)).ToList();
        if (dropped.Count > 0)
            throw new NotSupportedException($"This {type.Name} cannot be created with all that was recorded. {string.Join("; ", dropped.Select(d => $"{d.Key}: {d.Value}"))}.");

        if (routes.Count == 0)
        {
            throw new NotSupportedException(problems.Count == 0
                ? $"{type.Name} has no public method that creates one in a document."
                : $"No method creates this {type.Name}. {string.Join("; ", problems.OrderBy(p => p, StringComparer.Ordinal))}.");
        }

        if (routes.Count > 1 && routes[0].Members.Count == routes[1].Members.Count && routes[0].Defaults == routes[1].Defaults)
            throw new NotSupportedException($"{routes[0].Text} and {routes[1].Text} fit this {type.Name} equally well.");

        return Invoke(routes[0].Method, null, routes[0].Arguments)
               ?? throw new InvalidOperationException($"{routes[0].Text} returned nothing.");
    }

    /// <summary>
    /// Sets a recorded member: through the property of that name, or for <c>GetX</c> through the one
    /// method <c>SetX</c> with one parameter. Throws what the setter throws, and when the value cannot
    /// become what it takes.
    /// </summary>
    /// <returns>False when the object has no such setter.</returns>
    public bool TrySet(object target, string member, ValueNode value)
    {
        var setters = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name == member && p.GetIndexParameters().Length == 0)
            .Select(p => p.GetSetMethod())
            .OfType<MethodInfo>()
            .ToList();
        if (setters.Count == 0 && member.StartsWith("Get", StringComparison.Ordinal))
        {
            setters = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "Set" + member.Substring(3) && !m.ContainsGenericParameters && m.GetParameters().Length == 1)
                .ToList();
        }

        if (setters.Count != 1) return false;

        Invoke(setters[0], target, [_values.ToValue(value, setters[0].GetParameters()[0].ParameterType)]);
        return true;
    }

    /// <summary>The methods that the rule in the remarks selects.</summary>
    internal static IEnumerable<MethodInfo> Factories(Type type, Type document) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.StartsWith("Create", StringComparison.Ordinal)
                        && type.Name.EndsWith(m.Name.Substring("Create".Length), StringComparison.Ordinal)
                        && !m.ContainsGenericParameters && type.IsAssignableFrom(m.ReturnType)
                        && m.GetParameters() is { Length: > 0 } parameters && parameters[0].ParameterType == document);

    private sealed record Route(MethodInfo Method, string Text, object?[] Arguments, HashSet<string> Members, int Defaults);

    private Route? Plan(MethodInfo method, object document, IReadOnlyDictionary<string, ValueNode> members,
        List<string> problems, IDictionary<string, string> unusable)
    {
        var parameters = method.GetParameters();
        var text = $"{method.DeclaringType!.Name}.{method.Name}({string.Join(", ", parameters.Select(p => p.ParameterType.Name + " " + p.Name))})";
        var arguments = new object?[parameters.Length];
        arguments[0] = document;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var fits = true;
        for (var i = 1; i < parameters.Length; i++)
        {
            var name = ObjectBinder.BareName(parameters[i].Name ?? "");
            // The ordinal-first of several, so that the choice does not depend on the dictionary's order.
            var member = members.Keys
                .Where(m => string.Equals(ObjectBinder.BareName(m), name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m, StringComparer.Ordinal).FirstOrDefault();
            if (member is not null)
            {
                try
                {
                    arguments[i] = _values.ToValue(members[member], parameters[i].ParameterType);
                    if (arguments[i] is not null)
                    {
                        used.Add(member);
                        continue;
                    }

                    problems.Add($"{text}: '{parameters[i].Name}' is recorded as null");
                }
                catch (Exception exception)
                {
                    unusable[member] = $"{text}: '{parameters[i].Name}': {ExceptionText.Describe(exception, message: true)}";
                }

                fits = false;
            }
            else if (parameters[i].HasDefaultValue)
            {
                arguments[i] = parameters[i].DefaultValue;
            }
            else
            {
                problems.Add($"{text}: no recorded member supplies '{parameters[i].Name}'");
                fits = false;
            }
        }

        return fits ? new Route(method, text, arguments, used, parameters.Length - 1 - used.Count) : null;
    }

    /// <summary>Holds the target and the arguments (see <see cref="Held"/>), and throws what the method threw, unwrapped.</summary>
    private static object? Invoke(MethodInfo method, object? target, object?[] arguments)
    {
        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException exception)
        {
            ExceptionDispatchInfo.Capture(ExceptionText.Unwrap(exception)).Throw();
            throw;
        }
        finally
        {
            GC.KeepAlive(arguments);
            GC.KeepAlive(target);
        }
    }
}
