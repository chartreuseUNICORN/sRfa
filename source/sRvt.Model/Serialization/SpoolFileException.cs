// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.IO;

namespace sRvt.Serialization;

/// <summary>
/// The temporary file of a capture could not be made, written or read back, for example because the disk is full. A
/// failure of the whole capture, never of the element in hand: a caller that goes on after one element fails must let
/// this through, or what it makes looks complete and is not.
/// </summary>
public sealed class SpoolFileException(string message, Exception innerException) : IOException(message, innerException);
