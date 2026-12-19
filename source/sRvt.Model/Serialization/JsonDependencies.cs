using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace sRvt.Serialization;

/// <summary>
/// Help for an application that hosts this library on .NET Framework beside other add-ins, as Revit
/// 2022 to 2024 does, where System.Text.Json can end up with another add-in's dependencies.
/// </summary>
public static class JsonDependencies
{
    /// <summary>
    /// Make the assemblies in <paramref name="folder"/> use the System.Text.Json and dependencies in that
    /// same folder, whatever copies other add-ins have loaded. The library never does this by itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call it once at startup, before any other use of sRvt, with the folder your application ships
    /// its files in, sRvt.Model included. It stays in force for the life of the process and answers only
    /// requests made by assemblies in that folder, so other applications keep their own copies.
    /// </para>
    /// <para>
    /// It cannot help when another application's sRvt.Model is the one in use, because sRvt is unsigned
    /// and the first copy loaded can win. Nor can it help where .NET Framework picks a loaded copy
    /// without asking, as it may for one of exactly the version asked for.
    /// </para>
    /// <para>
    /// It installs a process-wide <see cref="AppDomain.AssemblyResolve"/> handler and puts it first. An
    /// application that uses Nice3point.Revit.Toolkit must not call it inside the toolkit's
    /// <c>OnStartup</c> or <c>Execute</c>: the toolkit puts the old handlers back when those end.
    /// </para>
    /// </remarks>
    /// <returns>
    /// True when the pin is in place. False on .NET, which needs none, and when the folder holds none of the files.
    /// </returns>
    public static bool PinTo(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            throw new ArgumentException("A folder is required.", nameof(folder));

        return AssemblyPin.Install(folder);
    }

    /// <summary>
    /// When <paramref name="exception"/> shows that System.Text.Json or one of its dependencies could not
    /// be loaded, or that a type or member in them is missing, text that lists the loaded versions.
    /// Null for anything else, and when a <see cref="JsonLoadException"/> in it says so already.
    /// </summary>
    public static string? Explain(Exception exception)
    {
        if (exception is null) throw new ArgumentNullException(nameof(exception));

        string? missing = null;
        for (var ex = exception; ex != null; ex = ex.InnerException)
        {
            if (ex is JsonLoadException) return null;
            missing = Missing(ex) ?? missing;
        }

        return missing is null ? null : Describe(missing);
    }

    /// <summary>Run code that uses System.Text.Json, so that a load failure leaves as a <see cref="JsonLoadException"/>.</summary>
    /// <remarks>
    /// The code must be in the lambda, or in a method it calls: the runtime loads types when it compiles
    /// a method, which for the caller is before this try block.
    /// </remarks>
    internal static T Guard<T>(Func<T> useJson)
    {
        try
        {
            return useJson();
        }
        catch (Exception ex) when (Explain(ex) is not null)
        {
            throw new JsonLoadException(Explain(ex)!, ex);
        }
    }

    /// <summary>
    /// What of the JSON set <paramref name="ex"/> says is missing, or null. The caller's own code runs
    /// inside a read or write and can throw the same exception types, so the type alone proves nothing.
    /// </summary>
    private static string? Missing(Exception ex) => ex switch
    {
        FileNotFoundException file => MissingAssembly(file.FileName),
        FileLoadException file => MissingAssembly(file.FileName),
        BadImageFormatException file => MissingAssembly(file.FileName),
        MissingMemberException => MissingMember(ex.Message),
        // Only the runtime can set TypeName.
        TypeLoadException { TypeName.Length: > 0 } type when InSet.IsMatch(type.Message) => type.TypeName,
        _ => null
    };

    private static readonly Regex InSet = new(
        "'(" + string.Join("|", AssemblyPin.Names.Select(Regex.Escape)) + "), Version=", RegexOptions.IgnoreCase);

    /// <summary>The runtime reports an assembly by its full name. An ordinary file has a path.</summary>
    private static string? MissingAssembly(string? fileName)
    {
        if (fileName is null || !InSet.IsMatch("'" + fileName))
            return null;

        var name = new AssemblyName(fileName);
        return $"{name.Name} {name.Version}";
    }

    /// <summary>The runtime quotes the member: <c>'Int32 Some.Type.Method(Some.Argument)'</c>.</summary>
    private static string? MissingMember(string message)
    {
        var quoted = Regex.Match(message, @"'(?:[^'(]* )?([^'( ]+)\.([^'(. ]+)(\(|')");
        if (!quoted.Success)
            return null;

        // "Type..ctor" leaves a dot, and a generic type has its arguments in angle brackets.
        var type = Regex.Replace(quoted.Groups[1].Value.TrimEnd('.'), "<.*>", "");
        var inSet = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => AssemblyPin.Names.Contains(a.GetName().Name, StringComparer.OrdinalIgnoreCase))
            // Some of them only point to a type of the framework's.
            .Any(a => a.GetType(type, throwOnError: false) is { } found && found.Assembly == a);
        return inSet ? type + "." + quoted.Groups[2].Value : null;
    }

    /// <summary>
    /// Names and versions only. A capture may record an exception's message as a warning, and a folder
    /// can name a user, a client or a server.
    /// </summary>
    private static string Describe(string missing)
    {
        var text = new StringBuilder();
        text.AppendLine("System.Text.Json or something it needs could not be loaded, or was loaded in versions that do not fit together.");
        text.Append("Missing: ").AppendLine(missing);
        text.AppendLine("Loaded:");
        foreach (var copies in AppDomain.CurrentDomain.GetAssemblies()
                     .Select(a => a.GetName())
                     .Where(IsInvolved)
                     .GroupBy(a => $"  {a.Name} {a.Version}")
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(copies.Key).AppendLine(copies.Count() > 1 ? $" ({copies.Count()} copies)" : "");
        }

        text.Append("Restart the host application before trying again: a failed load is remembered for the whole session.");
        return text.ToString();
    }

    private static bool IsInvolved(AssemblyName assembly) =>
        assembly.Name.StartsWith("sRvt.", StringComparison.Ordinal)
        || AssemblyPin.Names.Contains(assembly.Name, StringComparer.OrdinalIgnoreCase);
}
