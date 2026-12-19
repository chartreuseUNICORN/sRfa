using System;

// The harness finds this marker by its full name, so that a command needs no reference to the harness.
namespace RvtDevHarness;

/// <summary>
/// Marks a command that only reads. While the harness's gate is closed, such a command runs inside a
/// transaction that is always rolled back, and cannot start one of its own. While the gate is open the
/// marker does nothing. Revit itself ignores it.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class HarnessQueryAttribute : Attribute;
