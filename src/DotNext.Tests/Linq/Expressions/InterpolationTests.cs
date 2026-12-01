using System.Linq.Expressions;

namespace DotNext.Linq.Expressions;

public sealed class InterpolationTests : Test
{
    [Fact]
    public static void PlainString()
    {
        var str = InterpolationExpression.PlainString($"Hello, {"Sally".Quoted}");
        NotEmpty(str.Arguments);
        Equal(typeof(string), str.Type);
        Equal("Hello, {0}", str.Format);
        IsType<ConstantExpression>(str.Arguments[0]);
        IsAssignableFrom<MethodCallExpression>(str.Reduce());
    }

    [Fact]
    public static void FormattableString()
    {
        var str = InterpolationExpression.FormattableString($"Hello, {"Sally".Quoted}");
        NotEmpty(str.Arguments);
        Equal(typeof(FormattableString), str.Type);
        Equal("Hello, {0}", str.Format);
        IsType<ConstantExpression>(str.Arguments[0]);
        IsAssignableFrom<MethodCallExpression>(str.Reduce());
    }

    [Fact]
    public static void InterpolatedString()
    {
        var str = InterpolationExpression.Create($"Hello, {"Sally".Quoted}");
        NotEmpty(str.Arguments);
        Equal(typeof(string), str.Type);
        Equal("Hello, {0}", str.Format);
        IsAssignableFrom<InvocationExpression>(str.Reduce());
    }

    [Fact]
    public static void PlainStringMultipleAndValueTypeArguments()
    {
        var noArgs = Expression.Lambda<Func<string>>(InterpolationExpression.PlainString($"Hello")).Compile();
        Equal("Hello", noArgs());

        var escaped = Expression.Lambda<Func<string>>(InterpolationExpression.PlainString($"{{Hello}}")).Compile();
        Equal("{Hello}", escaped());

        var twoArgs = Expression.Lambda<Func<string>>(InterpolationExpression.PlainString($"{1.Quoted} + {2.Quoted}")).Compile();
        Equal("1 + 2", twoArgs());

        var threeArgs = Expression.Lambda<Func<string>>(InterpolationExpression.PlainString($"{1.Quoted}, {2.Quoted}, {"3".Quoted}")).Compile();
        Equal("1, 2, 3", threeArgs());

        var fourArgs = Expression.Lambda<Func<string>>(InterpolationExpression.PlainString($"{1.Quoted}-{2.Quoted}-{3.Quoted}-{4.Quoted}")).Compile();
        Equal("1-2-3-4", fourArgs());
    }

    [Fact]
    public static void FormattableStringValueTypeArguments()
    {
        var expr = InterpolationExpression.FormattableString($"Count={42.Quoted}, Name={"test".Quoted}");
        var compiled = Expression.Lambda<Func<FormattableString>>(expr).Compile();
        var formatted = compiled();
        Equal("Count={0}, Name={1}", formatted.Format);
        Equal("Count=42, Name=test", formatted.ToString());
    }
}