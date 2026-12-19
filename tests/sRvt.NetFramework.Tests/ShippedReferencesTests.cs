using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using FluentAssertions;
using sRvt.Serialization;
using Xunit;

namespace sRvt.NetFramework.Tests;

/// <summary>
/// Only sRvt.Model may use System.Text.Json and its dependencies. Any other assembly references the exact
/// version that ships, which .NET Framework binds without asking the pin, and shares with other add-ins.
/// </summary>
public sealed class ShippedReferencesTests(ShippedReferencesTests.Addin addin) : IClassFixture<ShippedReferencesTests.Addin>
{
    [Fact]
    public void Only_sRvt_Model_uses_the_json_set_in_the_add_in_for_NET_Framework()
    {
        var shipped = Directory.GetFiles(addin.Folder, "sRvt*.dll").Where(f => Path.GetFileName(f) != "sRvt.Model.dll").ToList();

        shipped.Select(Path.GetFileName).Should().Contain(["sRvt.Addin.dll", "sRvt.Capture.Project.dll"]);
        shipped.SelectMany(f => Uses(f, IsInSet)).Should().BeEmpty();
    }

    /// <summary>
    /// An older sRvt.Model, loaded first by another add-in, has none of these types. Error and report code
    /// must work with it too, so only <c>ExceptionText</c> may use them: it catches their absence.
    /// </summary>
    [Fact]
    public void The_add_in_uses_JsonDependencies_only_where_its_absence_is_caught() =>
        Uses(Path.Combine(addin.Folder, "sRvt.Addin.dll"), IsNewInModel).Should().Equal("sRvt.Addin: ExceptionText");

    /// <summary>sRvt.Index brings a native library, which must never get into Revit's process.</summary>
    [Fact]
    public void The_add_in_ships_no_SQLite() =>
        Directory.GetFiles(addin.Folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName)
            .Where(f => f!.Contains("sqlite", StringComparison.OrdinalIgnoreCase) || f.StartsWith("sRvt.Index", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty();

    /// <summary>"Assembly: Type" for every type with code that uses the set.</summary>
    private static IEnumerable<string> Uses(string path, Func<MetadataReader, EntityHandle, bool> isUsed)
    {
        using var file = new PEReader(File.OpenRead(path));
        var data = file.GetMetadataReader();
        var assembly = Path.GetFileNameWithoutExtension(path);

        if (!data.AssemblyReferences.Any(a => isUsed(data, a)) && !data.TypeReferences.Any(t => isUsed(data, t)))
            return [];

        var tokens = data.TypeReferences.Where(t => isUsed(data, t)).Select(t => MetadataTokens.GetToken(t))
            .Concat(data.MemberReferences.Where(m => isUsed(data, data.GetMemberReference(m).Parent)).Select(m => MetadataTokens.GetToken(m)))
            .ToHashSet();
        for (var row = 1; row <= data.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            var handle = MetadataTokens.MethodSpecificationHandle(row);
            if (tokens.Contains(MetadataTokens.GetToken(data.GetMethodSpecification(handle).Method)))
                tokens.Add(MetadataTokens.GetToken(handle));
        }

        var users = new HashSet<string>();
        foreach (var handle in data.MethodDefinitions)
        {
            var method = data.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
                continue;

            var code = file.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            if (Enumerable.Range(0, Math.Max(0, code.Length - 3)).Any(i => tokens.Contains(BitConverter.ToInt32(code, i))))
                users.Add(assembly + ": " + OuterType(data, method.GetDeclaringType()));
        }

        // A reference that no code uses, such as one in a signature, still counts.
        return users.Count > 0 ? users : [assembly];
    }

    private static string OuterType(MetadataReader data, TypeDefinitionHandle handle)
    {
        while (data.GetTypeDefinition(handle).GetDeclaringType() is { IsNil: false } outer)
            handle = outer;
        return data.GetString(data.GetTypeDefinition(handle).Name);
    }

    private static bool IsInSet(MetadataReader data, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.AssemblyReference => AssemblyPin.Names.Contains(
            data.GetString(data.GetAssemblyReference((AssemblyReferenceHandle)handle).Name)),
        HandleKind.TypeReference => IsInSet(data, data.GetTypeReference((TypeReferenceHandle)handle).ResolutionScope),
        _ => false
    };

    private static bool IsNewInModel(MetadataReader data, EntityHandle handle) =>
        handle.Kind == HandleKind.TypeReference
        && data.GetString(data.GetTypeReference((TypeReferenceHandle)handle).Name) is "JsonDependencies" or "JsonLoadException";

    public sealed class Addin
    {
        public string Folder { get; } = BuildAddin();
    }

    /// <summary>Built here, so that the test never reads an old build, or none. It is not installed.</summary>
    private static string BuildAddin()
    {
        var project = Path.GetFullPath(typeof(ShippedReferencesTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "AddinProject").Value!);
        // No build server may outlive the command: it would keep the output stream open.
        var start = new ProcessStartInfo("dotnet",
            ["build", project, "-c", "Debug.R24", "-p:SkipAddinDeploy=true", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-v:q"])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        // What the outer "dotnet test" sets for its own MSBuild.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, output);
        return Path.Combine(Path.GetDirectoryName(project)!, "bin", "Debug.R24");
    }
}
