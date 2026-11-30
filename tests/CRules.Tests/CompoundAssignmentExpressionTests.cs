// Portions adapted from dotnet/roslyn, Copyright (c) .NET Foundation and Contributors.
// MIT license and pinned upstream provenance: Roslyn/NOTICE.md.
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;

namespace CRules.Tests;

public sealed class CompoundAssignmentExpressionTests
{
    public static IEnumerable<object[]> Cases() => new (string, string)[]
    {
        ("roslyn_short", "short b = 100; b -= 70; var first = b; b *= 2; return first * 100 + b;"),
        ("roslyn_string", "string s = \"123\"; s += 789.ToString(); s += 987.ToString(); return s;"),
        ("roslyn_enum", "var e = CompoundFlags.Both; return (e &= ~CompoundFlags.High);"),
        ("grouped_enum_complement", "var e = CompoundFlags.Both; return (e &= (~CompoundFlags.High));"),
        ("roslyn_operator", "var a = new CompoundNumber(); a += 5; return a.Value;"),
        ("user_defined_shift", "var a = new CompoundNumber { Value = 3 }; return (a <<= 2).Value;"),
        ("roslyn_local_nullable", "int? i1 = null; return i1 ??= ctx.GetInt(1);"),
        ("roslyn_local_reference", "string s1 = null; return s1 ??= ctx.GetString();"),
        ("roslyn_local_statement", "object o = null; o ??= \"As Statement\"; return o;"),
        ("roslyn_shift_int", "int i = 1; return (i <<= 32) + (i <<= 33) + (i <<= -1);"),
        ("roslyn_shift_long", "long l = long.MaxValue; return (l >>= 64) - (l >>= 65);"),
        ("roslyn_rhs_user_defined", "int? i1 = null; return ctx.Kind(i1 ??= new CompoundFallback(ctx));"),
        ("roslyn_rhs_reference", "CompoundNumber c1 = null; return (c1 ??= new CompoundFallback(ctx)).Value;"),
        ("roslyn_rhs_null", "CompoundNumber c4 = null; return c4 ??= null;"),
        ("roslyn_property", """
            var c = new CompoundProperty(ctx);
            var first = c.P1 ??= ctx.GetInt(1);
            var second = c.P1 ??= ctx.GetInt(2);
            var third = c.P2 ??= ctx.GetInt(3);
            var fourth = c.P2 ??= ctx.GetInt(4);
            return first * 10 + second;
            """),
        ("all_arithmetic", "var a = 30; var b = 10; var n = (a += b *= 2) - (b -= 4) + (a /= 5); return n * 10 + (b %= 6);"),
        ("evaluation_order", "var a = 2; var n = a += (a = 10); return n * 100 + a;"),
        ("branching", "var a = 2; return 1 < 2 ? (a *= 4) : (a += ctx.GetInt(10));"),
        ("left_shift_small", "byte b = 129; int shift = 1; return ctx.Kind(b <<= shift);"),
        ("right_shift_signed", "int a = -16; return a >>= 2;"),
        ("right_shift_unsigned", "uint a = 0x80000000u; return a >>= 1;"),
        ("shift_count", "byte b = 129; byte shift = 33; return b <<= shift;"),
        ("nullable_shift", "int? a = 2; int? shift = 4; return a <<= shift;"),
        ("nullable_shift_null", "int? a = 2; int? shift = null; return a <<= shift;"),
        ("small_bitwise", "ushort a = 0xf0; a |= 0xf; a ^= 0x33; return a &= 0xf0;"),
        ("unsigned_bitwise", "uint a = 0xf0u; a |= 0xf; a ^= 0x33; return a &= 0xf0;"),
        ("bool_bitwise", "bool a = false; return a &= ctx.GetBool(true);"),
        ("nullable_bool_bitwise", "bool? a = null; a &= ctx.GetBool(false); return a |= ctx.GetBool(true);"),
        ("nullable_bool_xor", "bool? a = null; return a ^= ctx.GetBool(true);"),
        ("nullable_arithmetic", "short? a = 10; return a += 3;"),
        ("nullable_arithmetic_null", "int? a = 10; return a += null;"),
        ("signed_constant_conversion", "ulong a = 10; a += 1; a ^= 1L; return a;"),
        ("char_arithmetic", "char a = 'A'; return a += 'B';"),
        ("enum_bitwise", "var f = CompoundFlags.Low; f |= CompoundFlags.High; return f ^= CompoundFlags.Low;"),
        ("enum_bitwise_zero", "var f = CompoundFlags.Low; return f &= 0;"),
        ("enum_add", "var f = CompoundFlags.Low; return f += 1;"),
        ("enum_subtract", "var f = CompoundFlags.Both; return f -= CompoundFlags.Low;"),
        ("nullable_enum_bitwise", "CompoundFlags? f = CompoundFlags.Low; return f |= CompoundFlags.High;"),
        ("coalesce_type", "int? n = null; return ctx.Kind(n ??= 60);"),
        ("coalesce_nullable_type", "int? n = null; int? r = null; return ctx.Kind(n ??= r);"),
        ("coalesce_target_new", "CompoundNumber a = null; return (a ??= new()).Value;"),
        ("coalesce_target_new_nullable", "int? n = null; return ctx.Kind(n ??= new());"),
        ("coalesce_nested", "int? a = null; int? b = null; return (a ??= b ??= ctx.GetInt(3)) + (a ??= ctx.GetInt(9));"),
        ("coalesce_nested_method_argument", "int? a = null; return ctx.Kind(a ??= ctx.GetInt(3));"),
        ("coalesce_boxed", "object a = null; a ??= ctx.GetInt(1); return a ??= ctx.GetInt(2);"),
        ("dictionary_alias", "var values = ctx.Values; values[\"key\"] ??= 4; return values[\"key\"] <<= 1;"),
        ("dictionary", """
            var first = ctx.Receiver()[ctx.Key()] ??= ctx.GetInt(3);
            var second = ctx.Receiver()[ctx.Key()] ??= ctx.GetInt(4);
            return first * 100 + second * 10 + (ctx.Receiver()[ctx.Key()] += ctx.GetInt(5)).Value;
            """),
        ("property_return_value", "var c = new CompoundProperty(ctx); return (c.Normalized += ctx.GetInt(3)) * 10 + c.Normalized;"),
        ("captured_receiver", """
            var c = new CompoundProperty(ctx) { Normalized = 1 };
            var original = c;
            var assigned = c.Normalized += (c = new CompoundProperty(ctx) { Normalized = 2 }).Normalized;
            return assigned * 100 + original.Normalized * 10 + c.Normalized;
            """),
    }.SelectMany(test => Enum.GetValues<RuleExecutionMode>().Select(mode => new object[] { mode, test.Item1, test.Item2 }));

    [Theory]
    [MemberData(nameof(Cases))]
    public void Assignment_values_and_side_effects_match_Roslyn_CSharp9(RuleExecutionMode mode, string id, string body)
    {
        var native = Native(body);
        using var image = new MemoryStream();
        var emit = native.Emit(image);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var oracle = Assembly.Load(image.ToArray()).GetType("Oracle")!.GetMethod("Run")!;
        var expectedInput = new CompoundProbe();
        var expected = oracle.Invoke(null, [expectedInput]);

        var input = new CompoundProbe();
        var result = Compiler(mode).Compile<CompoundProbe, object>(body);
        Assert.True(result.Success, id + "\n" + string.Join("\n", result.Diagnostics));
        Assert.Equal(expected, result.RequireExecutable().Execute(input));
        Assert.Equal(expectedInput.Log, input.Log);
        Assert.Equal(expectedInput.Values["key"], input.Values["key"]);
    }

    [Theory]
    [InlineData("byte n = 0; return n += 256;", "CS0031")]
    [InlineData("int n = 0; return n += 1.5;", "CS0266")]
    [InlineData("int n = 0; return n ??= 2;", "CS0019")]
    [InlineData("int n = 16; long count = 1; return n >>= count;", "CS0019")]
    [InlineData("ulong n = 16; long y = 1; return n += y;", "CS0034")]
    [InlineData("var n = CompoundFlags.Both; return n &= ~(byte)CompoundFlags.High;", "CS0019")]
    [InlineData("int n = 16; return n >>>= 1;", "CS8773")]
    [InlineData("int n = 16; return n >>> 1;", "CS8773")]
    [InlineData("var c = new CompoundProperty(ctx); return c?.P1 ??= 1;", "CS8773|CS0131")]
    [InlineData("var c = new CompoundProperty(ctx); return c.WriteOnly ??= 1;", "CS0154")]
    [InlineData("var c = new CompoundProperty(ctx); return c.ReadOnly += 1;", "CS0200")]
    public void Invalid_CSharp9_assignments_are_rejected(string body, string nativeDiagnostic)
    {
        Assert.Contains(Native(body).GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error
            && nativeDiagnostic.Split('|').Contains(d.Id));
        Assert.False(Compiler(RuleExecutionMode.Interpreted).Compile<CompoundProbe, object>(body).Success);
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void CSharp14_instance_compound_operator_is_outside_the_rule_language()
    {
        const string body = "var n = new CompoundInstanceOnly(); n += 5; return n.Value;";
        Assert.Contains(Native(body).GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var compiler = new RuleCompiler(new() { ReferencedTypes = [typeof(CompoundInstanceOnly)] });
        Assert.False(compiler.Compile<CompoundProbe, object>(body).Success);
    }
#endif

    [Theory]
    [InlineData("const n = 1; return n += 1;", "CRL2004")]
    [InlineData("var c = ctx.Property; return c.P1 ??= 1;", "CRL2003")]
    [InlineData("var c = new CompoundProperty(ctx); return c.InitOnly ??= 1;", "CRL2003")]
    [InlineData("var c = new int[] { 0 }; return c[0] |= 1;", "CRL2003")]
    [InlineData("var c = new List<int> { 0 }; return c[0] <<= 1;", "CRL2003")]
    [InlineData("return ctx.ReadOnly[\"key\"] ??= 1;", "CRL2003")]
    [InlineData("bool? n = true; n ??= ctx.Values.TryGetValue(\"key\", out var value); return value;", "CRL3001")]
    public void Existing_rule_write_permissions_apply(string body, string code)
    {
        var result = Compiler(RuleExecutionMode.Interpreted).Compile<CompoundProbe, object>(body);
        Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("P1", "var c = new CompoundProperty(ctx); return c.P1 ??= 2;")]
    [InlineData("set_P1", "var c = new CompoundProperty(ctx); return c.P1 ??= 2;")]
    [InlineData("Item", "return ctx.Values[\"key\"] += 2;")]
    [InlineData("set_Item", "return ctx.Values[\"key\"] += 2;")]
    [InlineData("op_Addition", "var n = new CompoundNumber(); return n += 5;")]
    [InlineData("op_Implicit", "var n = new CompoundNumber(); return n += 5;")]
    public void Member_policy_is_applied_to_reads_operators_conversions_and_writes(string denied, string body)
    {
        var result = Compiler(RuleExecutionMode.Interpreted, denied).Compile<CompoundProbe, object>(body);
        Assert.Equal("CRL4002", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData(RuleExecutionMode.JitCompiled)]
    [InlineData(RuleExecutionMode.Interpreted)]
    public void Coalescing_reads_the_dictionary_indexer_and_keeps_general_implicit_conversions(RuleExecutionMode mode)
    {
        var compiler = Compiler(mode);
        const string rule = "return ctx.Receiver()[ctx.Key()] ??= ctx.GetInt(1);";
        var input = new CompoundProbe();
        input.Values.Clear();
        Assert.Throws<KeyNotFoundException>(() => compiler.Compile<CompoundProbe, object>(rule).RequireExecutable().Execute(input));
        Assert.Equal("receiver;key;", input.Log);
        Assert.Empty(input.Values);

        var json = new JsonObject();
        var writeJson = compiler.Compile<JsonObject, JsonNode>("return ctx[\"key\"] ??= \"value\";").RequireExecutable();
        var value = writeJson.Execute(json);
        Assert.Same(value, writeJson.Execute(json));
        Assert.Same(json["key"], value);
        Assert.Equal("value", value.GetValue<string>());
    }

    private static Microsoft.CodeAnalysis.CSharp.CSharpCompilation Native(string body) =>
        RoslynCompatibilityTests.CompileNative("using System.Collections.Generic; using CRules.Tests; " +
            "public static class Oracle { public static object Run(CompoundProbe ctx) { " + body + " } }");

    private static RuleCompiler Compiler(RuleExecutionMode mode, string? denied = null) => new(new()
    {
        ExecutionMode = mode,
        ReferencedTypes = [typeof(CompoundFlags), typeof(CompoundProperty), typeof(CompoundNumber), typeof(CompoundFallback), typeof(List<>)],
        IsMemberAllowed = member => member.Name != denied
    });
}

public enum CompoundFlags : byte { Low = 1, High = 2, Both = 3 }

public sealed class CompoundNumber
{
    public int Value { get; init; }
    public static implicit operator CompoundNumber(int value) => new() { Value = value };
    public static int operator +(CompoundNumber a, int b) => a.Value + b;
    public static CompoundNumber operator <<(CompoundNumber a, int b) => new() { Value = a.Value << b };
}

#if NET8_0_OR_GREATER
public sealed class CompoundInstanceOnly
{
    public int Value { get; private set; }
    public void operator +=(int value) { Value += value; }
}
#endif

public sealed class CompoundFallback(CompoundProbe probe)
{
    public static implicit operator int(CompoundFallback value) => value.GetNumber();
    public static implicit operator CompoundNumber(CompoundFallback value) => new() { Value = value.GetNumber() };
    private int GetNumber() { probe.Trace("conversion;"); return 8; }
}

public sealed class CompoundProperty(CompoundProbe probe)
{
    private int? _nullable;
    private object? _reference;
    private int _normalized;
    public int? P1 { get { probe.Trace("getP1;"); return _nullable; } set { probe.Trace("setP1;"); _nullable = value; } }
    public object? P2 { get { probe.Trace("getP2;"); return _reference; } set { probe.Trace("setP2;"); _reference = value; } }
    public int Normalized { get { probe.Trace("getN;"); return _normalized; } set { probe.Trace("setN;"); _normalized = value + 1; } }
    public int? WriteOnly { set => _nullable = value; }
    public int ReadOnly => _normalized;
    public int? InitOnly { get; init; }
}

public sealed class CompoundProbe
{
    public Dictionary<string, int?> Values { get; } = new() { ["key"] = null };
    public IReadOnlyDictionary<string, int?> ReadOnly => Values;
    public CompoundProperty Property => new(this);
    public string Log { get; private set; } = "";
    public void Trace(string item) => Log += item;
    public Dictionary<string, int?> Receiver() { Trace("receiver;"); return Values; }
    public string Key() { Trace("key;"); return "key"; }
    public int GetInt(int i) { Trace("int" + i + ";"); return i; }
    public string GetString() { Trace("string;"); return "text"; }
    public bool GetBool(bool b) { Trace(b ? "true;" : "false;"); return b; }
    public string Kind(byte value) => "byte:" + value;
    public string Kind(int value) => "int:" + value;
    public string Kind(int? value) => "nullable:" + value;
}
