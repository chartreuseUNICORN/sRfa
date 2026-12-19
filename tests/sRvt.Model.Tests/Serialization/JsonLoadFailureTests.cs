using System;
using System.IO;
using System.Reflection;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Which failures count as System.Text.Json not loading. What the runtime itself throws is tested in
/// sRvt.NetFramework.Tests.
/// </summary>
public class JsonLoadFailureTests
{
    private const string Private = @"\\server\home\jdoe\Client Tower\x.dll";

    public static TheoryData<Exception> FromTheCallersCode =>
    [
        new MissingMethodException("mine"),
        new MissingMethodException("Method not found: 'Void Acme.Tool.Run(System.Text.Json.JsonElement)'."),
        new MissingMethodException("Acme.Tool", "Run"),
        new MissingFieldException("mine"),
        new TypeLoadException("mine"),
        new TypeLoadException("Could not load type 'X' from assembly 'System.Text.Json, Version=8.0.0.5'."),
        new BadImageFormatException("bad", Private),
        new FileLoadException("could not load", Private),
        new FileLoadException("could not load"),
        new FileNotFoundException("not found", Private),
        new FileNotFoundException("not found", "Acme.Tool, Version=1.0.0.0, Culture=neutral"),
        new TypeInitializationException("Acme.Tool", new MissingMethodException("mine")),
    ];

    [Theory]
    [MemberData(nameof(FromTheCallersCode))]
    public void The_callers_own_failure_passes_through_unchanged(Exception failure)
    {
        JsonDependencies.Explain(failure).Should().BeNull();

        FluentActions.Invoking(() => CanonicalJson.Write(new[] { 1 }, new FailingStream(failure)))
            .Should().Throw<Exception>().Which.Should().BeSameAs(failure);
        FluentActions.Invoking(() => CanonicalJson.Serialize(new Failing { Failure = failure }))
            .Should().Throw<Exception>().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public void Creating_an_object_without_a_constructor_is_not_a_load_failure() =>
        FluentActions.Invoking(() => CanonicalJson.Serialize(new NoConstructor())).Should().Throw<MissingMethodException>();

    [Fact]
    public void A_failed_load_is_explained_without_any_folder()
    {
        var failure = new FileNotFoundException(
            "Could not load " + Private + @" or C:\Users\jdoe", "System.Memory, Version=4.0.1.2, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51");

        var thrown = FluentActions.Invoking(() => CanonicalJson.Serialize(new Failing { Failure = failure }))
            .Should().Throw<JsonLoadException>().Which;

        thrown.InnerException.Should().BeSameAs(failure);
        thrown.Message.Should().Contain("Missing: System.Memory 4.0.1.2")
            .And.Contain("  System.Text.Json " + typeof(System.Text.Json.JsonDocument).Assembly.GetName().Version)
            .And.NotContain("jdoe").And.NotContain("Client Tower").And.NotContain(@"\").And.NotContain("/");
    }

    [Theory]
    [InlineData("Method not found: 'Void System.Text.Json.JsonElement.WriteTo(System.Text.Json.Utf8JsonWriter)'.", "System.Text.Json.JsonElement.WriteTo")]
    [InlineData("Method not found: 'Void System.Text.Json.Utf8JsonWriter..ctor(System.IO.Stream)'.", "System.Text.Json.Utf8JsonWriter.ctor")]
    [InlineData("Method not found: '!!0 System.Text.Json.JsonSerializer.Deserialize(System.String)'.", "System.Text.Json.JsonSerializer.Deserialize")]
    [InlineData("Method not found: '!0 System.Text.Json.Serialization.JsonConverter`1<System.Int32>.Read(Int32)'.", "System.Text.Json.Serialization.JsonConverter`1.Read")]
    [InlineData("Field not found: 'System.Text.Json.JsonElement._gone'.", "System.Text.Json.JsonElement._gone")]
    public void A_missing_member_of_the_set_is_named(string message, string member) =>
        JsonDependencies.Explain(new TargetInvocationException(new MissingMethodException(message)))
            .Should().Contain("Missing: " + member + Environment.NewLine);

    /// <summary>The class is internal, so it is reached by name.</summary>
    [Theory]
    [InlineData(typeof(NoConstructor), "JsonLoadFailureTests+NoConstructor.Encoder")]
    [InlineData(typeof(OtherEncoder), "System.Object.UnsafeRelaxedJsonEscaping")]
    public void Options_without_the_encoder_give_an_error_that_names_the_member(Type options, string member)
    {
        var set = typeof(CanonicalJson).Assembly.GetType("sRvt.Serialization.RelaxedEscaping", true)!
            .GetMethod("WithRelaxedEscaping", BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(options);

        FluentActions.Invoking(() => set.Invoke(null, [Activator.CreateInstance(options)]))
            .Should().Throw<TargetInvocationException>().WithInnerException<MissingMemberException>()
            .Which.Message.Should().Contain(member);
    }

    [Fact]
    public void A_missing_encoder_is_explained_as_a_load_failure() =>
        JsonDependencies.Explain(new MissingMemberException("System.Text.Json.JsonSerializerOptions", "Encoder"))
            .Should().Contain("Missing: System.Text.Json.JsonSerializerOptions.Encoder");

    public class OtherEncoder
    {
        public object? Encoder { get; set; }
    }

    public class Failing
    {
        [System.Text.Json.Serialization.JsonIgnore] public Exception Failure { get; set; } = null!;
        public int Value => throw Failure;
    }

    public class NoConstructor
    {
        public object? Value => Activator.CreateInstance(typeof(string));
    }

    private sealed class FailingStream(Exception failure) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw failure;
        public override void Write(ReadOnlySpan<byte> buffer) => throw failure;
    }
}
