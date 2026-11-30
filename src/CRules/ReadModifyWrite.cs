using System.Linq.Expressions;
using DynamicExpresso.Exceptions;

namespace CRules;

internal static class ReadModifyWrite
{
    internal static Expression Lower(Expression target, string assignment, Expression right,
        Func<Expression, string, Expression, Expression> bindBinary)
    {
        List<ParameterExpression> locals = [];
        List<Expression> steps = [];
        ParameterExpression Capture(Expression value, string name)
        {
            var local = Expression.Variable(value.Type, name);
            locals.Add(local);
            steps.Add(Expression.Assign(local, value));
            return local;
        }

        // Capture the location, then its value, before running any part of the RHS.
        target = target switch
        {
            MemberExpression member => Expression.MakeMemberAccess(
                Capture(member.Expression!, "__crules_assignment_receiver"), member.Member),
            IndexExpression index => Expression.MakeIndex(Capture(index.Object!, "__crules_assignment_receiver"),
                index.Indexer, index.Arguments.Select((key, i) => Capture(key, "__crules_assignment_key_" + i)).ToArray()),
            _ => target
        };
        var oldValue = Capture(target, "__crules_assignment_old");
        steps.Add(assignment == "??="
            ? Coalesce(target, oldValue, right)
            : Compound(target, oldValue, assignment[..^1], right, bindBinary));
        return Expression.Block(locals, steps);
    }

    private static Expression Compound(Expression target, Expression oldValue, string op, Expression right,
        Func<Expression, string, Expression, Expression> bindBinary)
    {
        var operation = Predefined(oldValue, op, right) ?? bindBinary(oldValue, op, right);
        var value = ImplicitConversions.TryBind(operation, target.Type);
        if (value is null)
        {
            if (operation is not BinaryExpression binary
                || binary.Method is not null && binary.Method.DeclaringType != typeof(decimal)
                || op is not ("<<" or ">>") && ImplicitConversions.TryBind(right, target.Type) is null)
                throw new ParseException($"运算结果不能写回 {target.Type.Name}。", 0);
            try { value = Expression.Convert(operation, target.Type); }
            catch (InvalidOperationException) { throw new ParseException($"运算结果不能转换为 {target.Type.Name}。", 0); }
        }
        return Expression.Assign(target, value);
    }

    private static readonly Type[] IntegralTypes = [typeof(int), typeof(uint), typeof(long), typeof(ulong)];
    private static readonly Type[] ArithmeticTypes = [.. IntegralTypes, typeof(float), typeof(double), typeof(decimal)];

    private static Expression? Predefined(Expression left, string op, Expression right)
    {
        var leftType = NonNullable(left.Type);
        var rightType = NonNullable(right.Type);
        bool isNull = ImplicitConversions.IsNullLiteral(right);
        bool lifted = left.Type != leftType || right.Type != rightType || isNull;
        if (leftType.IsEnum && (IsNumeric(rightType) || rightType == leftType || isNull))
            return EnumOperation(left, op, right, leftType, lifted);

        if (op is "&" or "|" or "^" && leftType == typeof(bool) && (rightType == typeof(bool) || isNull))
            return MakeBinary(op, ImplicitConversions.Bind(left, Lift(typeof(bool), lifted)),
                ImplicitConversions.Bind(right, Lift(typeof(bool), lifted)));

        if (!IsNumeric(leftType) || !(IsNumeric(rightType) || isNull)) return null;
        return NumericOperation(left, op, right, lifted);
    }

    private static Expression EnumOperation(Expression left, string op, Expression right, Type enumType, bool lifted)
    {
        var enumOperandType = Lift(enumType, lifted);
        var storage = Lift(Enum.GetUnderlyingType(enumType), lifted);
        var operand = op is "&" or "|" or "^" or "-"
            ? ImplicitConversions.TryBind(right, enumOperandType) : null;
        if (operand is not null)
            operand = Expression.Convert(operand, storage);
        else if (op is "+" or "-")
            operand = ImplicitConversions.TryBind(right, storage);
        if (operand is null) throw InvalidOperator(left, op, right);

        // Enum subtraction returning its underlying value is converted back by
        // the same predefined explicit conversion permitted for a compound write.
        return Expression.Convert(NumericOperation(Expression.Convert(left, storage), op, operand, lifted), enumOperandType);
    }

    private static Expression NumericOperation(Expression left, string op, Expression right, bool lifted)
    {
        if (op is "<<" or ">>")
        {
            var type = NonNullable(left.Type);
            var promoted = type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ? type : typeof(int);
            var value = ImplicitConversions.TryBindStandard(left, Lift(promoted, lifted));
            var count = ImplicitConversions.TryBindStandard(right, Lift(typeof(int), lifted));
            if (value is not null && count is not null) return MakeBinary(op, value, count);
        }
        else
        {
            bool integralOperands = IsIntegral(NonNullable(left.Type))
                && (IsIntegral(NonNullable(right.Type)) || ImplicitConversions.IsNullLiteral(right));
            var candidates = integralOperands || op is "&" or "|" or "^" ? IntegralTypes : ArithmeticTypes;
            foreach (var candidate in candidates)
            {
                var type = Lift(candidate, lifted);
                if (ImplicitConversions.TryBindStandard(left, type) is { } value
                    && ImplicitConversions.TryBindStandard(right, type) is { } operand)
                    return MakeBinary(op, value, operand);
            }
        }
        throw InvalidOperator(left, op, right);
    }

    private static BinaryExpression MakeBinary(string op, Expression left, Expression right) =>
        Expression.MakeBinary(op switch
        {
            "+" => ExpressionType.Add,
            "-" => ExpressionType.Subtract,
            "*" => ExpressionType.Multiply,
            "/" => ExpressionType.Divide,
            "%" => ExpressionType.Modulo,
            "&" => ExpressionType.And,
            "|" => ExpressionType.Or,
            "^" => ExpressionType.ExclusiveOr,
            "<<" => ExpressionType.LeftShift,
            ">>" => ExpressionType.RightShift,
            _ => throw new ArgumentOutOfRangeException(nameof(op))
        }, left, right);

    private static Type NonNullable(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static Type Lift(Type type, bool lifted) => lifted ? typeof(Nullable<>).MakeGenericType(type) : type;

    private static bool IsNumeric(Type type) => !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.Char and <= TypeCode.Decimal;

    private static bool IsIntegral(Type type) => Type.GetTypeCode(type) is >= TypeCode.Char and <= TypeCode.UInt64;

    private static ParseException InvalidOperator(Expression left, string op, Expression right) =>
        new($"运算符 {op}= 不适用于 {left.Type.Name} 与 {right.Type.Name}。", 0);

    private static Expression Coalesce(Expression target, Expression oldValue, Expression right)
    {
        var underlying = Nullable.GetUnderlyingType(target.Type);
        if (underlying is null && target.Type.IsValueType)
            throw new ParseException("??= 的左侧必须是引用类型或可空值类型。", 0);

        var hasValue = underlying is null
            ? (Expression)Expression.ReferenceNotEqual(oldValue, Expression.Constant(null, target.Type))
            : Expression.TypeIs(oldValue, underlying);
        var unwrappedRight = underlying is not null && !ImplicitConversions.IsDynamic(right)
            ? ImplicitConversions.TryBind(right, underlying) : null;

        if (unwrappedRight is null)
            return Expression.Condition(hasValue, oldValue, Expression.Assign(target, ImplicitConversions.Bind(right, target.Type)));

        var result = Expression.Variable(underlying!, "__crules_assignment_result");
        var fill = Expression.Block([result], Expression.Assign(result, unwrappedRight),
            Expression.Assign(target, Expression.Convert(result, target.Type)), result);
        return Expression.Condition(hasValue, Expression.Convert(oldValue, underlying!), fill);
    }
}
