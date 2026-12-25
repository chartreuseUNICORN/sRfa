using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using FluentAssertions;
using sRvt.Serialization;
using Xunit;

namespace sRvt.NetFramework.Tests;

/// <summary>
/// sRvt beside another add-in in one .NET Framework process. See sRvt.NetFramework.Host for what each
/// step does.
/// </summary>
public sealed class JsonDependenciesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "srvt-" + Guid.NewGuid().ToString("N"));
    private readonly string _addin;
    private readonly string _other;
    private readonly string _program;

    public JsonDependenciesTests()
    {
        _addin = Directory.CreateDirectory(Path.Combine(_root, "addin")).FullName;
        _other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        _program = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "program")).FullName, "host.exe");

        CopyFiles(Metadata("HostFolder"), _addin);
        File.Copy(Path.Combine(Metadata("HostFolder"), "HostProgram.exe"), _program);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Without_the_pin_the_clash_of_issue_12_happens_and_is_explained()
    {
        OtherHasOnlyMemory();
        var output = Run("memory", "byname", "srvtfile");

        output.Should().StartWith("srvtfile JsonLoadException: ")
            .And.Contain("TypeInitializationException: The type initializer for 'System.Text.Json.JsonSerializer'")
            .And.Contain("MissingMethodException: Method not found: 'Int32 System.Text.Encodings.Web.TextEncoder.FindFirstCharacterToEncodeUtf8(");

        var message = output.Substring(0, output.IndexOf("srvtfile TypeInitializationException", StringComparison.Ordinal));
        message.Should().Contain("Missing: System.Text.Encodings.Web.TextEncoder.FindFirstCharacterToEncodeUtf8")
            .And.Contain("  System.Memory 4.0.1.1")
            .And.Contain("  System.Memory 4.0.1.2")
            .And.Contain("  sRvt.Model ");
        message.Should().NotContain(@"\").And.NotContain("/", "a message names no folder");
    }

    [Fact]
    public void With_the_pin_everything_comes_from_the_folder_it_names()
    {
        OtherHasOnlyMemory();
        var output = Run("memory", "byname", "pin", "srvtfile", "loaded");

        output.Should().StartWith("pin True" + Environment.NewLine + "srvtfile ok");
        AssertLoadedFromAddin(output, exceptFromOther: "System.Memory 4.0.1.1");
    }

    [Fact]
    public void An_add_in_alone_needs_the_pin_for_the_version_sRvt_Model_asks_for()
    {
        // sRvt.Model is built against 8.0.0.0, and the .NET Framework file is 8.0.0.5.
        Run("srvt").Should().StartWith("srvt JsonLoadException: ")
            .And.Contain("Missing: System.Text.Json 8.0.0.0")
            .And.Contain("FileNotFoundException: Could not load file or assembly 'System.Text.Json, Version=8.0.0.0");
        Run("pin", "srvt").Should().Contain("srvt ok");
    }

    [Fact]
    public void The_copy_compiled_into_the_add_in_works_before_any_of_the_files_is_loaded() =>
        Run("linked", "srvt").Should().StartWith("linked True" + Environment.NewLine + "srvt ok");

    [Theory]
    [InlineData("linked", "byfolder")]
    [InlineData("byfolder", "linked")]
    public void Another_add_in_with_the_same_System_Text_Json_keeps_its_own_System_Memory(string first, string second)
    {
        CopyFiles(Metadata("OtherMemoryFolder"), _other);

        Run("byfolder", "other").Should().Contain("other ok read 1", "it works without sRvt");
        Run(first, second, "other", "srvt").Should().Contain("other ok read 1").And.Contain("srvt ok " + _addin);
        Run(first, second, "srvt", "other").Should().Contain("other ok read 1").And.Contain("srvt ok " + _addin);
    }

    [Theory]
    [InlineData("linked", "byfolder")]
    [InlineData("byfolder", "linked")]
    public void Another_add_in_that_ships_sRvt_Model_keeps_its_own_System_Text_Json(string first, string second)
    {
        CopyFiles(Metadata("OtherJsonFolder"), _other);

        Run("byfolder", "other").Should().Contain("other ok wrote", "it works without our pin");
        Run(first, second, "other").Should().Contain("other ok wrote");
        Run(first, second, "other", "srvtfile").Should().Contain("other ok wrote").And.Contain("srvtfile ok " + _addin);
    }

    /// <summary>The price of leaving others alone: their sRvt.Model is theirs to supply, even when it is the one we get.</summary>
    [Fact]
    public void When_another_add_ins_sRvt_Model_is_in_use_the_pin_does_not_help_and_the_message_says_what_is_missing()
    {
        File.Copy(Path.Combine(_addin, "sRvt.Model.dll"), Path.Combine(_other, "sRvt.Model.dll"));

        Run("linked", "othersrvt", "srvt").Should().Contain("srvt JsonLoadException: ")
            .And.Contain("Missing: System.Text.Json 8.0.0.0")
            .And.NotContain(" ok ");
    }

    [Fact]
    public void A_copy_of_the_same_version_that_has_already_failed_is_not_reused()
    {
        CopyFiles(_addin, _other);
        File.Copy(Metadata("OtherMemory"), Path.Combine(_other, "System.Memory.dll"), overwrite: true);

        var output = Run("memory", "byname", "othersrvtfile", "linked", "srvtfile");

        output.Should().Contain("othersrvtfile MissingMethodException: ").And.Contain("srvtfile ok " + _addin);
    }

    [Fact]
    public void Another_add_ins_half_loaded_copy_of_the_same_versions_is_not_mixed_with_ours()
    {
        CopyFiles(_addin, _other);

        var output = Run("loadhalf", "linked", "srvt", "loaded");

        output.Should().Contain("srvt ok " + _addin);
        output.Should().Contain("loaded System.Text.Json 8.0.0.5 " + _addin)
            .And.Contain("loaded System.Text.Encodings.Web 8.0.0.0 " + _addin)
            .And.Contain("loaded System.Memory 4.0.1.2 " + _addin);
    }

    [Fact]
    public void Code_in_the_folder_can_exchange_json_types_with_sRvt_Model() =>
        Run("linked", "share").Should().Contain("share True");

    /// <summary>Any other reference could be bound to another add-in's copy without asking the pin.</summary>
    [Fact]
    public void SRvt_Model_references_only_System_Text_Json_and_not_in_the_version_that_ships()
    {
        using var file = new PEReader(File.OpenRead(Path.Combine(_addin, "sRvt.Model.dll")));
        var model = file.GetMetadataReader();
        var pinned = model.AssemblyReferences.Select(model.GetAssemblyReference)
            .Where(a => AssemblyPin.Names.Contains(model.GetString(a.Name)));
        var shipped = AssemblyName.GetAssemblyName(Path.Combine(_addin, "System.Text.Json.dll")).Version;

        pinned.Should().ContainSingle().Which.Version.Should().BeLessThan(shipped);
    }

    [Fact]
    public void The_report_finds_the_System_Text_Json_of_each_sRvt_Model()
    {
        CopyFiles(Metadata("OtherJsonFolder"), _other);

        var output = Run("linked", "byfolder", "othersrvtfile", "srvtfile", "jsoncopy");

        foreach (var folder in new[] { _addin, _other })
            output.Should().Contain($"{Path.Combine(folder, "sRvt.Model.dll")} uses {Path.Combine(folder, "System.Text.Json.dll")}");
    }

    [Fact]
    public void Requests_of_other_code_are_left_to_other_handlers()
    {
        OtherHasOnlyMemory();
        Run("memory", "byname", "pin", "ask").Should().Contain("ask " + Path.Combine(_other, "System.Memory.dll"));
    }

    [Fact]
    public void The_pin_goes_ahead_of_earlier_handlers_and_is_installed_once() =>
        Run("byname", "pin", "pin", "handlers").Should().Contain("handlers sRvt.Model HostProgram" + Environment.NewLine);

    [Fact]
    public void The_pinned_names_are_what_sRvt_Model_ships_on_NET_Framework() =>
        Directory.GetFiles(_addin, "*.dll").Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(AssemblyPin.Names.Append("sRvt.Model"));

    [Fact]
    public void On_NET_nothing_is_installed() => AssemblyPin.Install(_addin).Should().BeFalse();

    private void AssertLoadedFromAddin(string output, string exceptFromOther)
    {
        var lines = output.Split(Environment.NewLine)
            .Where(line => line.StartsWith("loaded System.", StringComparison.Ordinal)
                           && !line.StartsWith("loaded " + exceptFromOther, StringComparison.Ordinal))
            .ToList();
        lines.Should().Contain(line => line.StartsWith("loaded System.Memory 4.0.1.2 ", StringComparison.Ordinal))
            .And.OnlyContain(line => line.Contains(_addin));
    }

    private void OtherHasOnlyMemory() => File.Copy(Metadata("OtherMemory"), Path.Combine(_other, "System.Memory.dll"));

    private static void CopyFiles(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*.dll"))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    }

    private string Run(params string[] steps)
    {
        using var process = Process.Start(new ProcessStartInfo(_program, new[] { _addin, _other }.Concat(steps))
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, output);
        return output;
    }

    private static string Metadata(string key) => Path.GetFullPath(
        typeof(JsonDependenciesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!);
}
