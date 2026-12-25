using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace sRvt.Model.Tests;

/// <summary>Runs the Python of docs/READING.md as a reader would, on a small made-up capture.</summary>
public sealed class ReadingExamplesTests : IDisposable
{
    private const string TypeKey = "duct-type";

    private readonly string _folder = Directory.CreateTempSubdirectory("srvt-reading-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Shown as skipped, with the reason, where Python is not installed.</summary>
    private sealed class PythonFactAttribute : FactAttribute
    {
        public PythonFactAttribute()
        {
            if (Python is null) Skip = "Python 3 is not installed, so the examples of docs/READING.md were not run.";
        }
    }

    private static readonly string? Python = new[] { "python", "python3" }.FirstOrDefault(p =>
    {
        // Windows has a "python" that only opens the Store, so it must answer.
        try
        {
            return Run(p, Path.GetTempPath(), "-c", "import sys; print('srvt', sys.version_info[0])").Out.Trim() == "srvt 3";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    });

    private static (int Exit, string Out, string Err) Run(string program, string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill();
            throw new InvalidOperationException(program + " did not end.");
        }

        return (process.ExitCode, output.Result.Replace("\r\n", "\n"), error.Result);
    }

    private static Node Duct(ValueNode length, string type, string? spec = "autodesk.spec.aec:length-2.0.0") => new()
    {
        Class = "Autodesk.Revit.DB.Mechanical.Duct", Category = "OST_DuctCurves", Name = "Duct",
        Parameters =
        {
            new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "CURVE_ELEM_LENGTH", StorageType = "Double", Spec = spec, Value = length }
        },
        Members = { ["GetTypeId"] = ValueNode.FromRef(type) }
    };

    /// <summary>What "project settings and types" records of a duct.</summary>
    private static Node GeometryOnlyDuct(ValueNode type) => new()
    {
        Class = "Autodesk.Revit.DB.Mechanical.Duct", Category = "OST_DuctCurves", Name = "Duct",
        Members = { ["GetTypeId"] = type }
    };

    private static readonly Node DuctType = new() { Class = "Autodesk.Revit.DB.Mechanical.DuctType", Name = "Round \u00d8" };

    /// <summary>Runs every block in order, as one program, and gives what it printed and the lines of the CSV.</summary>
    private (string Output, string[] Csv) RunExamples(DocumentCapture capture, Action<JsonObject>? edit = null)
    {
        var blocks = Regex.Matches(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "READING.md")).Replace("\r\n", "\n"),
            "^```python\n(.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        blocks.Should().HaveCount(8);
        DocumentCaptureFile.Save(capture, Path.Combine(_folder, "model.project.zip"));
        if (edit is not null)
        {
            // As another writer may write it: the same content, laid out otherwise.
            var plain = Path.Combine(_folder, "model.project.json");
            DocumentCaptureFile.Save(capture, plain);
            var root = JsonNode.Parse(File.ReadAllText(plain))!.AsObject();
            edit(root);
            File.Delete(Path.Combine(_folder, "model.project.zip"));
            File.WriteAllText(plain, root.ToJsonString());
            File.Move(plain, Path.Combine(_folder, "model.project.zip"));
        }

        File.WriteAllText(Path.Combine(_folder, "example.py"), string.Join("\n", blocks));

        var (exit, output, error) = Run(Python!, _folder, "-X", "utf8", "example.py");

        exit.Should().Be(0, error);
        return (output, File.ReadAllLines(Path.Combine(_folder, "ducts.csv")));
    }

    [PythonFact]
    public void The_examples_run_on_a_capture_of_every_element()
    {
        var duct = Duct(ValueNode.FromDouble(10), TypeKey);
        duct.Geometry = new NodeGeometry { Shapes = { new PlacedShape { Shape = "shape-1" }, new PlacedShape { Shape = "shape-2" } } };
        var (output, csv) = RunExamples(new DocumentCapture
        {
            Geometry =
            {
                ["shape-1"] = new GeometryBlob { Summary = new GeometrySummary { Volume = 2.5 } },
                ["shape-2"] = new GeometryBlob()
            },
            Nodes =
            {
                ["duct-1"] = duct,
                ["duct-2"] = Duct(ValueNode.Denied(CaptureRedactor.Redacted), "BuiltInCategory.OST_DuctCurves"),
                ["duct-4"] = Duct(ValueNode.FromDouble(10), TypeKey, null),
                ["duct-5"] = Duct(ValueNode.FromDouble(10), TypeKey, "autodesk.spec.aec:other-1.0.0"),
                ["duct-3"] = new Node { Class = "Autodesk.Revit.DB.Mechanical.Duct", Stub = true },
                [TypeKey] = DuctType
            }
        });

        output.Should().Be("duct-1 length 3.048 m\nduct-2 length not recorded\n"
                           + "duct-4 length 10.000 in internal units, spec not recorded\n"
                           + "duct-5 length 10.000 in internal units of autodesk.spec.aec:other-1.0.0\n"
                           + "duct-1 Round \u00d8\nduct-2 no type in the file\nduct-4 Round \u00d8\nduct-5 Round \u00d8\n"
                           + "duct-1 shape volume 2.500 ft3\nduct-1 shape volume not recorded\n");
        csv.Should().Equal("id,type,length,unit", "duct-1,Round \u00d8,3.048,m", "duct-2,,,not recorded",
            "duct-4,Round \u00d8,10,\"in internal units, spec not recorded\"",
            "duct-5,Round \u00d8,10,in internal units of autodesk.spec.aec:other-1.0.0");
    }

    [PythonFact]
    public void The_example_opens_only_the_classes_asked_for()
    {
        var duct = Duct(ValueNode.FromDouble(10), TypeKey);
        RunExamples(new DocumentCapture
        {
            Geometry = { ["shape-1"] = new GeometryBlob() },
            Nodes = { ["duct-1"] = duct, [TypeKey] = DuctType, ["loose"] = new Node { Name = "no class" } }
        });
        File.WriteAllText(Path.Combine(_folder, "some.py"), """
            from example import read_package
            some = read_package("model.project.zip", classes=["Autodesk.Revit.DB.Mechanical.Duct"], shapes=False)
            print("|", list(some["tables"]), list(some["nodes"]), some["geometry"], some["schemaVersion"])
            """);

        var (exit, output, error) = Run(Python!, _folder, "-X", "utf8", "some.py");

        exit.Should().Be(0, error);
        output.Should().EndWith("| ['Autodesk.Revit.DB.Mechanical.Duct'] ['loose'] {} 2\n");
    }

    /// <summary>A classed node in <c>nodes</c>, in the long form, is valid in version 2 and is found as its table's rows are.</summary>
    [PythonFact]
    public void The_examples_find_a_node_written_in_the_long_form_in_nodes()
    {
        var capture = new DocumentCapture
        {
            Nodes = { ["duct-1"] = Duct(ValueNode.FromDouble(10), TypeKey), ["duct-2"] = Duct(ValueNode.FromDouble(20), TypeKey), [TypeKey] = DuctType }
        };
        var (output, _) = RunExamples(capture, root =>
        {
            var table = root["tables"]![Duct(ValueNode.Null(), TypeKey).Class!]!.AsObject();
            var row = table["duct-1"]!.AsObject();
            table.Remove("duct-1");
            row["class"] = "Autodesk.Revit.DB.Mechanical.Duct";
            root["nodes"] = new JsonObject { ["duct-1"] = row };
        });

        var text = File.ReadAllText(Path.Combine(_folder, "model.project.zip"));
        DocumentCaptureValidator.ValidateText(text).Should().BeEmpty("a classed node in nodes is the long form, which is valid");
        text.Should().Contain("\"nodes\":{\"duct-1\":{");
        output.Should().StartWith("duct-1 length 3.048 m\nduct-2 length 6.096 m\nduct-1 Round \u00d8\nduct-2 Round \u00d8\n");
    }

    [PythonFact]
    public void The_examples_run_on_a_capture_of_settings_and_types()
    {
        var (output, csv) = RunExamples(new DocumentCapture
        {
            Nodes =
            {
                ["duct-1"] = GeometryOnlyDuct(ValueNode.FromRef(TypeKey)),
                ["duct-2"] = GeometryOnlyDuct(ValueNode.Null()),
                // As in a real capture: no model element of such a file has its type in full.
                [TypeKey] = new Node { Class = DuctType.Class, Name = DuctType.Name, Stub = true }
            }
        });

        output.Should().Be("duct-1 length not recorded\nduct-2 length not recorded\nduct-1 Round \u00d8\nduct-2 no type in the file\n");
        csv.Should().Equal("id,type,length,unit", "duct-1,Round \u00d8,,not recorded", "duct-2,,,not recorded");
    }

    /// <summary>The four steps read a v2 file to exactly the nodes of its v1 twin, whose values are all written in full.</summary>
    [PythonFact]
    public void The_steps_read_a_v2_file_as_its_v1_twin()
    {
        var blocks = Regex.Matches(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "READING.md")).Replace("\r\n", "\n"),
            "^```python\n(.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline).Select(m => m.Groups[1].Value).Take(4).ToList();
        var versions = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", "Versions");
        foreach (var (v1, v2) in new[] { ("v1.capture.json", "v2.capture.json"), ("v1-geometry.capture.json", "v2-geometry.capture.json") })
        {
            File.Copy(Path.Combine(versions, v2), Path.Combine(_folder, "model.project.zip"), overwrite: true);
            File.Copy(Path.Combine(versions, v1), Path.Combine(_folder, "v1.json"), overwrite: true);
            File.WriteAllText(Path.Combine(_folder, "example.py"), string.Join("\n", blocks) + """

                with open("v1.json", encoding="utf-8") as file:
                    twin = json.load(file)["nodes"]
                print("same" if nodes == twin else "different")
                print("v1 itself", "same" if {key: node(raw) for key, raw in twin.items()} == twin else "different")
                """);

            var (exit, output, error) = Run(Python!, _folder, "-X", "utf8", "example.py");

            exit.Should().Be(0, error);
            output.Should().Be("same\nv1 itself same\n", v2);
        }
    }

    /// <summary>The API does not tell the unit of a double in a member, so a reader must be warned and the model has no place to guess one.</summary>
    [Fact]
    public void The_guide_and_the_schema_say_what_is_not_in_the_file()
    {
        var guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "READING.md"));
        guide.Should().Contain("is usually only a stub").And.NotContain("is in the file in full");
        guide.Should().Contain("**Doubles in `members` never have a spec,**").And.Contain("`VoltageType.ActualValue` is in volts");
        CaptureSchemaTests.Description("ValueNode", "asDouble").Should().Contain("For a double in `members` the file does not name the quantity")
            .And.Contain("volts for VoltageType.ActualValue");
        CaptureSchemaTests.Description("ParameterEntry", "spec").Should().Contain("Absent: not recorded.");
        typeof(ValueNode).GetProperties().Select(p => p.Name).Should().NotContain(["Spec", "Unit"]);
    }
}
