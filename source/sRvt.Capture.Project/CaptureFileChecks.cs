using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The checks of a double capture and their results. A check that throws is a failure of that check, and
/// the others are still made. Revit-free.
/// </summary>
internal sealed class CaptureFileChecks
{
    /// <summary>Null until both files were compared.</summary>
    public bool? Identical { get; private set; }

    public string? FirstDifference { get; private set; }

    /// <summary>Every member and parameter that differs, by class (<see cref="CaptureDifference.Places"/>).</summary>
    public List<string> Differences { get; private set; } = new();

    /// <summary>What the validator found, reading the file an entry at a time or whole (<see cref="ReadBack"/>). Null when neither finished.</summary>
    public List<string>? Problems { get; private set; }

    /// <summary>Each check that could not be made, and why.</summary>
    public List<string> Failed { get; } = new();

    public bool Passed => Identical == true && Problems is { Count: 0 } && Failed.Count == 0;

    /// <summary>Make one check. Whatever it throws goes to <see cref="Failed"/>.</summary>
    public void Try(string check, Action make)
    {
        try
        {
            make();
        }
        catch (Exception exception)
        {
            Failed.Add(check + ": " + exception.GetType().Name + ": " + exception.Message.Replace("\r", "").Replace('\n', ' '));
        }
    }

    /// <summary>Validate a file as <c>ProjectCaptureAttempt</c> does, without holding the capture.</summary>
    public void ValidateFile(string path) =>
        Try("validating the first file", () => Found(DocumentCaptureValidator.ValidateFile(path)));

    /// <summary>What one way of validating finds and the other does not still counts.</summary>
    private void Found(List<string> problems)
    {
        if (Problems is null)
            Problems = problems;
        else
            Problems.AddRange(problems.Except(Problems).ToList());
    }

    public void Compare(string first, string second)
    {
        Try("comparing the files", () => Identical = CaptureFileDifference.SameBytes(first, second));
        if (Identical != false)
            return;

        Try("finding the first difference", () =>
            FirstDifference = CaptureFileDifference.First(first, second) ?? "(no line differs; only the bytes between lines do)");
        Try("listing the differences by member", () =>
            Differences = CaptureDifference.Places(DocumentCaptureFile.Read(first), DocumentCaptureFile.Read(second)));
    }

    /// <summary>Read a file whole and validate that. One too large for a string or the JSON reader fails here.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ReadBack(string path) =>
        Try("reading the first file back", () =>
        {
            var text = CanonicalJson.ReadText(path);
            Found(DocumentCaptureValidator.Validate(DocumentCaptureFile.Parse(text), text));
        });

    public IEnumerable<string> Lines()
    {
        foreach (var failed in Failed)
            yield return "check failed  : FAIL " + failed;
        yield return "byte-identical: " + (Identical switch { true => "yes", false => "no", null => "not compared" });
        if (FirstDifference is not null)
            yield return "first diff    : " + FirstDifference;
        foreach (var difference in Differences)
            yield return "  " + difference;
        yield return "validator     : " + (Problems is null ? "not finished" : Problems.Count.ToString(CultureInfo.InvariantCulture) + " problems");
        foreach (var problem in (Problems ?? new List<string>()).Take(20))
            yield return "  " + problem;
    }
}
