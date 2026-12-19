// Based on FamilyDiff's AssemblyResolveScope (same owner).
// Also compiled into sRvt.Addin, which pins before sRvt.Model is loaded. So: nothing here may name a
// System.Text.Json or Revit type, or another type of sRvt.Model. Nor may it use spans, also not through
// extension methods on arrays, which newer C# binds to spans: System.Memory is one of the pinned files.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace sRvt.Serialization;

/// <summary>
/// On .NET Framework, answers the System.Text.Json requests of the assemblies in one folder with the
/// files in that folder, and with nothing else.
/// </summary>
/// <remarks>
/// <para>
/// All add-ins share one AppDomain, and another add-in's resolver may answer our requests with any copy
/// of the right name. When System.Text.Json and System.Text.Encodings.Web get different System.Memory
/// versions, each has its own <c>ReadOnlySpan</c>, and the first JSON call fails for the whole session.
/// Several versions loaded side by side are fine; mixing them in one set is not.
/// </para>
/// <para>
/// So the set is never mixed in either direction. Another add-in's assembly gets no answer, not even
/// sRvt.Model or the same System.Text.Json version: it may ship other versions of the rest.
/// </para>
/// <para>
/// The handler must be first, because the runtime takes the first answer. .NET Framework has no public
/// way to do that, so a private field of AppDomain is reordered. If that fails, the handler stays last.
/// </para>
/// </remarks>
internal static class AssemblyPin
{
    /// <summary>System.Text.Json and what it ships with on .NET Framework.</summary>
    internal static readonly string[] Names =
    [
        "System.Text.Json",
        "System.Text.Encodings.Web",
        "System.Memory",
        "System.Buffers",
        "System.Numerics.Vectors",
        "System.Runtime.CompilerServices.Unsafe",
        "System.Threading.Tasks.Extensions",
        "Microsoft.Bcl.AsyncInterfaces",
        "System.ValueTuple",
    ];

    private static readonly Dictionary<string, ResolveEventHandler> Installed = new(StringComparer.OrdinalIgnoreCase);

    [ThreadStatic] private static bool _resolving;

    /// <summary>
    /// Pin to the files in <paramref name="folder"/>. Never throws. A repeated call moves the handler
    /// back to the front. False on .NET, or when the folder holds none of the files.
    /// </summary>
    public static bool Install(string folder)
    {
        // Only .NET Framework calls its core library mscorlib.
        if (typeof(object).Assembly.GetName().Name != "mscorlib")
            return false;

        try
        {
            folder = Normalize(folder);
            lock (Installed)
            {
                if (!Installed.TryGetValue(folder, out var handler))
                {
                    var files = ReadFiles(folder);
                    if (files.Count == 0)
                        return false;

                    handler = (_, request) => Resolve(request, folder, files);
                    AppDomain.CurrentDomain.AssemblyResolve += handler;
                    Installed[folder] = handler;
                }

                MoveToFront(handler);
                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Dictionary<string, AssemblyName> ReadFiles(string folder)
    {
        var files = new Dictionary<string, AssemblyName>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Names)
        {
            var path = Path.Combine(folder, name + ".dll");
            if (File.Exists(path))
                files[name] = AssemblyName.GetAssemblyName(path);
        }

        return files;
    }

    private static void MoveToFront(ResolveEventHandler handler)
    {
        try
        {
            var field = typeof(AppDomain).GetField("_AssemblyResolve", BindingFlags.Instance | BindingFlags.NonPublic);
            var domain = AppDomain.CurrentDomain;

            // The lock the event's own add and remove take.
            lock (domain)
            {
                if (field?.GetValue(domain) is not ResolveEventHandler all || Array.IndexOf(all.GetInvocationList(), handler) < 0)
                    return;

                field.SetValue(domain, Delegate.Combine(handler, Delegate.Remove(all, handler)));
            }
        }
        catch (Exception)
        {
            // Still subscribed, only not first.
        }
    }

    private static Assembly? Resolve(ResolveEventArgs request, string folder, Dictionary<string, AssemblyName> files)
    {
        if (_resolving)
            return null;

        _resolving = true;
        try
        {
            var asked = new AssemblyName(request.Name);
            if (asked.Name is null || !files.TryGetValue(asked.Name, out var own))
                return null;

            // Nothing of ours asks for more than we ship, so this is someone else's request.
            if (asked.Version > own.Version)
                return null;

            if ((request.RequestingAssembly ?? Caller()) is not { } requester || !IsIn(requester, folder))
                return null;

            return Load(folder, asked.Name, files.ContainsKey(requester.GetName().Name ?? ""));
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            _resolving = false;
        }
    }

    /// <summary>
    /// LoadFile, because what LoadFrom loads is shared by version: it could return another add-in's copy,
    /// and the runtime would give ours to another add-in without asking. If code in the folder already
    /// has its own LoadFrom copy, sRvt.Model uses that too, so that they can exchange System.Text.Json
    /// types. The pinned files do not look for one: it could be using another add-in's System.Memory.
    /// </summary>
    private static Assembly Load(string folder, string name, bool forPinnedFile) =>
        (forPinnedFile
            ? null
            : AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name && IsIn(a, folder)))
        ?? Assembly.LoadFile(Path.Combine(folder, name + ".dll"));

    /// <summary>
    /// The runtime names the requester only for some ways of loading it. Otherwise it is taken to be
    /// the innermost code on the stack that is not the framework's.
    /// </summary>
    private static Assembly? Caller()
    {
        foreach (var frame in new StackTrace(fNeedFileInfo: false).GetFrames() ?? [])
        {
            if (frame.GetMethod()?.DeclaringType is not { } type || IsPin(type))
                continue;

            var assembly = type.Assembly;
            if (!assembly.IsDynamic && !assembly.GlobalAssemblyCache && assembly != typeof(object).Assembly)
                return assembly;
        }

        return null;
    }

    /// <summary>True for this class, its lambdas, and the copy of it in another sRvt assembly.</summary>
    private static bool IsPin(Type type) => (type.DeclaringType ?? type).FullName == typeof(AssemblyPin).FullName;

    private static bool IsIn(Assembly assembly, string folder) =>
        !assembly.IsDynamic
        && assembly.Location.Length > 0
        && string.Equals(Normalize(Path.GetDirectoryName(assembly.Location)!), folder, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string folder) =>
        Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
