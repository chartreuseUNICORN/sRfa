using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using sRvt;
using sRvt.Serialization;

public static class OtherAddin
{
    /// <summary>Writes with sRvt.Model, then hands it a type of its own System.Text.Json.</summary>
    public static string Run()
    {
        var text = Write();
        Share();
        return text;
    }

    // Apart, so that sRvt.Model itself is the first to ask for System.Text.Json.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Write() => "wrote " + CanonicalJson.Serialize(new[] { 1 }).Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Share() => _ = new DocumentCaptureUpgradeStep(1, (JsonObject _) => { });
}
