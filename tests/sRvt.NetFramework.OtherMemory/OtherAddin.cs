using System;
using System.Text.Json;

public static class OtherAddin
{
    /// <summary>Passes a span of its own System.Memory to its own System.Text.Json.</summary>
    public static string Run()
    {
        ReadOnlySpan<byte> json = "[1]"u8;
        return "read " + JsonSerializer.Deserialize<int[]>(json)!.Length;
    }
}
