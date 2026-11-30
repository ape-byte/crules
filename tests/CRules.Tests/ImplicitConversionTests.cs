// Portions from dotnet/roslyn, Copyright (c) .NET Foundation and Contributors.
// MIT license and pinned upstream provenance: Roslyn/NOTICE.md.
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;

namespace CRules.Tests;

public sealed class ImplicitConversionTests
{
    // Official snippets from UserDefinedConversionTests.cs, pinned in Roslyn/NOTICE.md.
    private const string ByteFixture = """
        public class Conv
        {
            static public implicit operator byte(Conv test) { return 1; }
            static public implicit operator Conv(byte val) { return null; }
        }
        """;
    private const string ByteBody = """
        Conv cl = new Conv();
        cl =  1;
        """;
    private const string AmbiguousFixture = """
        class A
        {
            public static implicit operator A(ulong x)
            {
                return null;
            }

            public static implicit operator A(long x)
            {
                return null;
            }
        }
        """;
    private const string AmbiguousBody = "A x = 1;";

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void Roslyn_ConvertByteLiteralToUserDefinedType(RuleExecutionMode mode)
    {
        var original = Emit(ByteFixture + "\nclass Test { public static void Main() {\n" + ByteBody + "\n} }");
        original.GetType("Test")!.GetMethod("Main")!.Invoke(null, null);

        var fixture = original.GetType("Conv")!;
        var result = Compile(mode, ByteBody + "\nreturn cl;", fixture, []);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Null(result.RequireExecutable().Execute());
    }

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void Roslyn_Bug11203_rejects_ambiguous_conversion(RuleExecutionMode mode)
    {
        var original = RoslynCompatibilityTests.CompileNative(
            AmbiguousFixture + "\nclass Program { static void Main() { " + AmbiguousBody + " } }");
        Assert.Equal("CS0457", Assert.Single(original.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);

        var fixture = Emit(AmbiguousFixture).GetType("A")!;
        var result = Compile(mode, AmbiguousBody + "\nreturn x;", fixture, []);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CRL3001", diagnostic.Code);
        Assert.Contains("不明确", diagnostic.Message);
    }

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void Source_and_target_operators_are_used_at_assignment_sites(RuleExecutionMode mode)
    {
        var compiler = new RuleCompiler(new()
        {
            ExecutionMode = mode,
            ReferencedTypes = [typeof(Converted), typeof(ConvertedHolder), typeof(Dictionary<,>)]
        });
        const string source = """
            Converted local = ctx.Input;
            var holder = new ConvertedHolder { Item = 7 };
            var assigned = holder.Item = ctx.Input;
            var dictionary = new Dictionary<string, Converted>() { ["initial"] = 2 };
            dictionary["key"] = ctx.Input;
            return local.Result + ";" + assigned.Result + ";" + holder.Item.Result + ";" + dictionary["key"].Result;
            """;
        var rule = compiler.Compile<ConversionProbe, string>(source).RequireExecutable();
        var input = new ConversionProbe();
        var oracleInput = new ConversionProbe();
        Assert.Equal(RoslynRun("string", "ConversionProbe", source, oracleInput), rule.Execute(input));
        Assert.Equal(oracleInput.Reads, input.Reads);
        Assert.Equal(3, input.Reads);

        var target = compiler.Compile<long, Converted>("return ctx;").RequireExecutable();
        Assert.Equal("target", target.Execute(1).Result);
    }

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void Lifted_operators_work_with_struct_and_reference_results(RuleExecutionMode mode)
    {
        var compiler = new RuleCompiler(new() { ExecutionMode = mode });
        var structResult = compiler.Compile<int?, LiftedNumber?>("return ctx;").RequireExecutable();
        Assert.Equal(RoslynRun("LiftedNumber?", "int?", "return ctx;", 8), structResult.Execute(8));
        Assert.Equal(RoslynRun("LiftedNumber?", "int?", "return ctx;", null), structResult.Execute(null));

        var reference = compiler.Compile<int?, Converted>("return ctx;").RequireExecutable();
        Assert.Equal(RoslynRun("Converted", "int?", "return ctx;", 8), reference.Execute(8));
        Assert.Equal(RoslynRun("Converted", "int?", "return ctx;", null), reference.Execute(null));

        var nullableTarget = compiler.Compile<int, RankedNumber?>("return ctx;").RequireExecutable();
        Assert.Equal(RoslynRun("RankedNumber?", "int", "return ctx;", 8), nullableTarget.Execute(8));
    }

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void JsonObject_uses_the_same_conversion_and_dictionary_write_rules(RuleExecutionMode mode)
    {
        var compiler = new RuleCompiler(new() { ExecutionMode = mode });
        var rule = compiler.Compile<JsonObject, JsonNode>("""
            var json = ctx;
            json["amount"] = 3.25m;
            json["optional"] = null;
            return (json["ABC"] = "Test");
            """).RequireExecutable();
        var input = new JsonObject();
        Assert.Same(rule.Execute(input), input["ABC"]);
        Assert.Equal("Test", input["ABC"]!.GetValue<string>());
        Assert.Equal(3.25m, input["amount"]!.GetValue<decimal>());
        Assert.True(input.ContainsKey("optional"));
        Assert.Null(input["optional"]);
    }

    [Fact]
    public void Explicit_operators_and_unauthorized_implicit_operators_are_rejected()
    {
        var normal = new RuleCompiler().Compile<int, ExplicitOnly>("return ctx;");
        Assert.Equal("CRL3001", Assert.Single(normal.Diagnostics).Code);

        var guarded = new RuleCompiler(new() { IsMemberAllowed = member => member.Name != "op_Implicit" });
        Assert.Equal("CRL4002", Assert.Single(guarded.Compile<long, Converted>("return ctx;").Diagnostics).Code);
    }

    [Fact]
    public void Standard_array_conversion_uses_CSharp_element_types()
    {
        var native = RoslynCompatibilityTests.CompileNative("""
            public class Oracle
            {
                public static uint[] Run(int[] ctx) { return ctx; }
            }
            """);
        Assert.Contains(native.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var compiler = new RuleCompiler();
        Assert.Equal("CRL3001", Assert.Single(compiler.Compile<int[], uint[]>("return ctx;").Diagnostics).Code);
        string[] values = ["sample"];
        Assert.Same(values, compiler.Compile<string[], object[]>("return ctx;").RequireExecutable().Execute(values));
    }

    private static Compilation<Executable> Compile(RuleExecutionMode mode, string code, Type result, InputParameter[] inputs) =>
        new RuleCompiler(new() { ExecutionMode = mode }).Compile(new CompileOptions
        {
            Code = code, ReturnType = result, Parameters = inputs
        });

    private static Assembly Emit(string source)
    {
        using var image = new MemoryStream();
        var compiled = RoslynCompatibilityTests.CompileNative(source).Emit(image);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        return Assembly.Load(image.ToArray());
    }

    private static object? RoslynRun(string result, string input, string code, object? argument) =>
        Emit("using System.Collections.Generic; using static CRules.Tests.ImplicitConversionTests; "
            + $"public static class Oracle {{ public static {result} Run({input} ctx) {{ {code} }} }}")
            .GetType("Oracle")!.GetMethod("Run")!.Invoke(null, [argument]);

    public sealed class ConversionProbe
    {
        public int Reads { get; private set; }
        public DerivedInput Input { get { Reads++; return new(); } }
    }

    public class BaseInput
    {
        public static implicit operator Converted(BaseInput value) => new("source");
    }
    public sealed class DerivedInput : BaseInput;
    public sealed record Converted(string Result)
    {
        public static implicit operator Converted(long value) => new("target");
    }
    public sealed class ConvertedHolder
    {
        public Converted? Item { get; set; }
    }
    public readonly record struct LiftedNumber(int Value)
    {
        public static implicit operator LiftedNumber(int value) => new(value + 1);
    }
    public readonly record struct RankedNumber(int Value)
    {
        public static implicit operator RankedNumber(int value) => new(1);
        public static implicit operator RankedNumber?(int value) => new RankedNumber(2);
    }
    public sealed record ExplicitOnly(int Value)
    {
        public static explicit operator ExplicitOnly(int value) => new(value);
    }
}
