using System.Reflection;
using sRvt.Reflection.Formaters;

// ReSharper disable once CheckNamespace
namespace sRvt.Reflection;

public partial class LookupComposer
{
    /// <summary>
    ///     Add events to the decomposition
    /// </summary>
    private void DecomposeEvents(BindingFlags bindingFlags)
    {
        if (!_options.IncludeEvents)
        {
            return;
        }

        var members = MemberDeclaringType.GetEvents(bindingFlags);
        foreach (var member in members)
        {
#if NETFRAMEWORK
            // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
#endif
            WriteEventMember(ReflexionFormater.FormatTypeName(member.EventHandlerType ?? typeof(object)), member);
        }
    }
}
