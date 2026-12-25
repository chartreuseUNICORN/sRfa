using System;
using System.IO;
using FluentAssertions;
using sRvt.Serialization;
using Xunit;

namespace sRvt.Model.Tests;

/// <summary>The nodes that are not elements, as a capture writes them (docs/FORMAT.md, "The document and its worksets").</summary>
public class DocumentRecordTests
{
    private const string Db = "Autodesk.Revit.DB.";
    private const string Workset = "Workset:4f1a2b3c-0000-4000-8000-000000000001";

    private static DocumentCapture Capture()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.RevitWarnings = true;
        capture.Types = null;
        capture.Nodes["Document"] = new Node
        {
            Class = Db + "Document", Name = capture.Source,
            Members =
            {
                ["Title"] = ValueNode.FromString(capture.Source ?? ""),
                ["ParameterBindings"] = ValueNode.FromMap(new()
                {
                    [SampleCapture.WallId] = ValueNode.FromObject(Db + "InstanceBinding", new()
                    {
                        ["Categories"] = ValueNode.FromList([], ordered: false),
                        ["Definition"] = ValueNode.FromObject(Db + "InternalDefinition", new()
                        {
                            ["Id"] = ValueNode.FromRef(SampleCapture.WallId), ["Name"] = ValueNode.FromString("Zone"),
                            ["VariesAcrossGroups"] = ValueNode.FromBool(true)
                        })
                    })
                }),
                ["GetWarnings"] = ValueNode.FromList([ValueNode.FromObject(Db + "FailureMessage", new()
                {
                    ["GetDescriptionText"] = ValueNode.FromString("Two elements overlap"),
                    ["GetFailingElements"] = ValueNode.FromList([ValueNode.FromRef(SampleCapture.WallId)], ordered: false)
                })], ordered: false)
            }
        };
        capture.Nodes[Workset] = new Node
        {
            Class = Db + "Workset", Name = "Shell",
            Members = { ["Id"] = ValueNode.FromObject(Db + "WorksetId", new() { ["IntegerValue"] = ValueNode.FromInteger(3) }), ["Name"] = ValueNode.FromString("Shell") }
        };
        return capture;
    }

    [Fact]
    public void A_capture_with_the_document_and_a_workset_is_valid_and_reads_back()
    {
        using var folder = new TemporaryFolder();
        var path = folder.In("record.project.json");
        var capture = Capture();

        DocumentCaptureFile.Save(capture, path);

        DocumentCaptureValidator.ValidateFile(path).Should().BeEmpty();
        DocumentCaptureComparer.Instance.Equals(DocumentCaptureFile.Read(path), capture).Should().BeTrue();

        capture.Nodes["Document"].Members["GetWarnings"].Items![0].Members!["GetFailingElements"].Items![0] = ValueNode.FromRef("nowhere");
        DocumentCaptureValidator.Validate(capture).Should().ContainSingle().Which.Should().Contain("nowhere");
    }

    [Fact]
    public void Fetch_gives_them_by_their_keys_and_brings_what_they_refer_to()
    {
        using var folder = new TemporaryFolder();
        var path = folder.In("record.project.json");
        DocumentCaptureFile.Save(Capture(), path);
        using var source = CaptureFileSource.Open(path, folder.Path);

        using var slice = CaptureFetch.Fetch(source, ["Document", Workset], new FetchOptions { Depth = 0 });
        slice.Save(folder.In("slice.project.json"));
        var read = DocumentCaptureFile.Read(folder.In("slice.project.json"));

        read.Nodes["Document"].Members["ParameterBindings"].Entries.Should().ContainKey(SampleCapture.WallId);
        read.Nodes[Workset].Name.Should().Be("Shell");
        read.Nodes[SampleCapture.WallId].Stub.Should().BeTrue("a reference must resolve in the slice too");
        DocumentCaptureValidator.Validate(read).Should().BeEmpty();
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("srvt-record-").FullName;
        public string In(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
