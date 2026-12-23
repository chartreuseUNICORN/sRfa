using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace sRvt.Capture.Project;

/// <summary>
/// What an object of settings has that a new one does not, member by member. The API says of such an object only that
/// one without settings equals a new one, so the new one is what says what the defaults are. Revit-free.
/// </summary>
/// <remarks>
/// The members are the public properties and the methods <c>GetX</c> without parameters. Each is read through a
/// delegate, because a document with many views is asked for hundreds of thousands of these objects.
/// </remarks>
internal sealed class Differences<T> where T : class
{
    private readonly List<Member> _members;
    private readonly T _standard;

    /// <param name="standard">
    /// A new one. Only read here, and kept: nothing says that a value it gave, such as a color, outlives it. Do not dispose it.
    /// </param>
    /// <param name="comparers">
    /// For each type of value that does not say itself what is equal, an <see cref="IEqualityComparer{T}"/>. A value of
    /// a class without one is never equal, so it is recorded always and not lost.
    /// </param>
    public Differences(T standard, params object[] comparers)
    {
        _standard = standard;
        _members = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetGetMethod() is not null && p.GetIndexParameters().Length == 0 && p.Name != "IsValidObject")
            .Select(p => (p.Name, Getter: p.GetGetMethod()!))
            .Concat(typeof(T).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => !m.IsSpecialName && !m.IsGenericMethod && m.DeclaringType != typeof(object) && m.GetParameters().Length == 0 &&
                            m.Name.StartsWith("Get", StringComparison.Ordinal) && m.Name != nameof(GetHashCode))
                .Select(m => (m.Name, Getter: m)))
            .Select(m => (Member)Activator.CreateInstance(typeof(Member<>).MakeGenericType(typeof(T), m.Getter.ReturnType), m.Name, m.Getter, standard, comparers)!)
            .ToList();
    }

    /// <summary>
    /// The members that differ, as <paramref name="encode"/> writes them, or null when there are none. One that
    /// throws is an error, unless it throws the same for a new one.
    /// </summary>
    public Dictionary<string, ValueNode>? Of(T value, Func<object?, ValueNode> encode)
    {
        Dictionary<string, ValueNode>? found = null;
        foreach (var member in _members)
        {
            if (member.Differs(value, encode) is { } differs)
                (found ??= new Dictionary<string, ValueNode>(StringComparer.Ordinal))[member.Name] = differs;
        }

        GC.KeepAlive(_standard);
        return found;
    }

    private abstract class Member(string name)
    {
        public string Name => name;

        public abstract ValueNode? Differs(T value, Func<object?, ValueNode> encode);
    }

    // Made through reflection, one for the type of each member.
    private sealed class Member<TValue> : Member
    {
        private readonly Func<T, TValue> _read;
        private readonly IEqualityComparer<TValue> _comparer;
        private readonly TValue? _standard;
        private readonly Type? _throws;

        public Member(string name, MethodInfo getter, T standard, object[] comparers) : base(name)
        {
            _read = (Func<T, TValue>)getter.CreateDelegate(typeof(Func<T, TValue>));
            _comparer = comparers.OfType<IEqualityComparer<TValue>>().FirstOrDefault() ?? EqualityComparer<TValue>.Default;
            try
            {
                _standard = _read(standard);
            }
            catch (Exception exception)
            {
                _throws = exception.GetType();
            }
        }

        public override ValueNode? Differs(T value, Func<object?, ValueNode> encode)
        {
            TValue read;
            try
            {
                read = _read(value);
                if (_throws is null && _comparer.Equals(read, _standard!))
                    return null;
            }
            catch (Exception exception)
            {
                return exception.GetType() == _throws ? null : ReadyMade.Error(exception);
            }

            return ReadyMade.Guarded(() => encode(read));
        }
    }
}
