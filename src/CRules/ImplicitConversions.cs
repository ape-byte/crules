using System.Linq.Expressions;
using System.Reflection;
using DynamicExpresso.Exceptions;

namespace CRules;

// Candidate selection follows Roslyn's UserDefinedImplicitConversions.cs for closed CLR types,
// including the nullable compatibility rules used by Roslyn for best-operator selection.
internal static class ImplicitConversions
{
    private readonly record struct Candidate(MethodInfo Operator, Type From, Type To, int LiftCount, bool Lifted);

    internal static Expression Bind(Expression value, Type target) =>
        TryBind(value, target) ?? throw new ParseException(IsNullLiteral(value)
            ? $"null 不能赋给非可空类型 {target.Name}。"
            : $"不能从 {value.Type.Name} 隐式转换为 {target.Name}。", 0);

    internal static bool IsDynamic(Expression value) => value is DynamicExpression
        || value is InvocationExpression invocation && DynamicCalls.IsCallSite(invocation);

    internal static bool IsNullLiteral(Expression value) =>
        value is ConstantExpression { Type: var type, Value: null } && type == typeof(object);

    internal static Expression? TryBindStandard(Expression value, Type target)
    {
        bool isNull = IsNullLiteral(value);
        return Standard(isNull ? null : value.Type, target, value as ConstantExpression)
            ? ConvertStandard(value, target, isNull) : null;
    }

    // An ambiguous conversion is a diagnostic, including when probing a nullable's underlying type.
    internal static Expression? TryBind(Expression value, Type target)
    {
        if (value.Type == target) return value;
        if (value.Type == typeof(object) && IsDynamic(value)) return Expression.Convert(value, target);

        if (TryBindStandard(value, target) is { } standard) return standard;

        var constant = value as ConstantExpression;
        Type? source = IsNullLiteral(value) ? null : value.Type;
        var candidates = FindCandidates(source, target, constant);
        if (candidates.Count == 0) return null;

        var from = MostSpecific(candidates.Select(c => c.From), source, sourceSide: true);
        var to = MostSpecific(candidates.Select(c => c.To), target, sourceSide: false);
        var matches = candidates.Where(c => c.From == from && c.To == to).OrderBy(c => c.LiftCount).Take(2).ToArray();
        if (matches.Length == 0 || matches.Length == 2 && matches[0].LiftCount == matches[1].LiftCount)
            throw new ParseException($"从 {source?.Name ?? "null"} 到 {target.Name} 的隐式转换不明确。", 0);

        var selected = matches[0];
        var operand = ConvertStandard(value, selected.From, source is null);
        var converted = selected.Lifted
            ? LowerLifted(operand, selected)
            : Expression.Call(selected.Operator, operand);
        return ConvertStandard(converted, target);
    }

    private static Expression LowerLifted(Expression operand, Candidate candidate)
    {
        // Expression.Convert can unwrap a null operand when the result is a
        // reference type. A lifted C# conversion instead skips the operator.
        var local = Expression.Variable(candidate.From, "__crules_lifted_operand");
        var underlying = Nullable.GetUnderlyingType(candidate.From)!;
        var call = Expression.Call(candidate.Operator, Expression.Convert(local, underlying));
        return Expression.Block([local], Expression.Assign(local, operand),
            Expression.Condition(Expression.TypeIs(local, underlying),
                ConvertStandard(call, candidate.To), Expression.Default(candidate.To)));
    }

    private static List<Candidate> FindCandidates(Type? source, Type target, ConstantExpression? constant)
    {
        List<Candidate> candidates = [];
        if (source?.IsInterface == true || source == typeof(void) || target.IsInterface) return candidates;

        var sourceValue = source is null ? null : Nullable.GetUnderlyingType(source);
        var targetValue = Nullable.GetUnderlyingType(target);
        var declaringTypes = new HashSet<Type> { targetValue ?? target };
        for (var type = sourceValue ?? source; type is not null; type = type.BaseType)
            declaringTypes.Add(type);

        foreach (var type in declaringTypes)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (!method.IsSpecialName || method.Name != "op_Implicit" || method.ContainsGenericParameters
                    || method.ReturnType == typeof(void) || method.GetParameters() is not [var parameter])
                    continue;

                var from = parameter.ParameterType;
                var to = method.ReturnType;
                if (Standard(source, from, constant) && Standard(to, target))
                {
                    // Roslyn ranks a conversion to a non-nullable value as a half-lifted
                    // candidate when its result is wrapped for a nullable assignment.
                    var rankedTo = targetValue is null ? to : MakeNullable(to) ?? to;
                    candidates.Add(new(method, from, rankedTo, rankedTo == to ? 0 : 1, false));
                }
                else if (sourceValue is not null && AcceptsNull(target) && MakeNullable(from) is { } liftedFrom)
                {
                    var liftedTo = MakeNullable(to) ?? to;
                    if (Standard(source, liftedFrom, constant) && Standard(liftedTo, target))
                        candidates.Add(new(method, liftedFrom, liftedTo, liftedTo == to ? 1 : 2, true));
                }
            }
        }
        return candidates;
    }

    private static Type? MostSpecific(IEnumerable<Type> types, Type? preferred, bool sourceSide)
    {
        var choices = types.Distinct().ToArray();
        if (choices.Contains(preferred)) return preferred;
        var best = choices.Where(type => choices.All(other => sourceSide
            ? Standard(type, other) : Standard(other, type))).Take(2).ToArray();
        return best.Length == 1 ? best[0] : null;
    }

    private static bool Standard(Type? source, Type target, ConstantExpression? constant = null)
    {
        if (target.IsByRef || target.IsPointer || target == typeof(void) || RuntimeCompatibility.IsByRefLike(target)) return false;
        if (source is null) return AcceptsNull(target);
        if (source == typeof(void) || source.IsByRef || source.IsPointer || RuntimeCompatibility.IsByRefLike(source)) return false;
        if (source == target) return true;
        if (Assignable(source, target)) return true;
        if (Nullable.GetUnderlyingType(source) is { } underlying && !target.IsValueType && target.IsAssignableFrom(underlying))
            return true;
        var sourceValue = Nullable.GetUnderlyingType(source) ?? source;
        var targetValue = Nullable.GetUnderlyingType(target) ?? target;
        return Numeric(sourceValue) && (Numeric(targetValue) || targetValue.IsEnum)
            && NumericConversions.Implicit(source, target, constant?.Value, constant is not null);
    }

    private static bool Assignable(Type source, Type target)
    {
        if (!target.IsAssignableFrom(source)) return false;
        if (!source.IsArray) return true;

        // CLR array assignability also treats some signed and unsigned element
        // types as interchangeable. C# array conversions require identity or
        // reference covariance of the element types.
        var sourceElement = source.GetElementType()!;
        var targetElement = target.IsArray ? target.GetElementType()
            : target.IsInterface && target.IsGenericType ? target.GetGenericArguments()[0] : null;
        return targetElement is null || sourceElement == targetElement
            || !sourceElement.IsValueType && !targetElement.IsValueType && Assignable(sourceElement, targetElement);
    }

    private static Expression ConvertStandard(Expression value, Type target, bool nullLiteral = false) =>
        value.Type == target ? value : nullLiteral ? Expression.Constant(null, target) : Expression.Convert(value, target);

    private static bool Numeric(Type type) =>
        !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.Char and <= TypeCode.Decimal;

    private static bool AcceptsNull(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    private static Type? MakeNullable(Type type) =>
        type.IsValueType && Nullable.GetUnderlyingType(type) is null && !RuntimeCompatibility.IsByRefLike(type)
            ? typeof(Nullable<>).MakeGenericType(type) : null;
}
