using System.Collections.Immutable;
using System.Linq.Expressions;
using static System.Globalization.CultureInfo;

namespace DotNext.Linq.Expressions;

public sealed class ExpressionBuilderTests : Test
{
    private static Predicate<T> MakeNullCheck<T>()
    {
        var param = Expression.Parameter(typeof(T), "input");
        return Expression.Lambda<Predicate<T>>(param.IsNull, param).Compile();
    }

    private static Predicate<T> MakeNotNullCheck<T>()
    {
        var param = Expression.Parameter(typeof(T), "input");
        return Expression.Lambda<Predicate<T>>(param.IsNotNull, param).Compile();
    }

    private static Func<T, string> MakeToString<T>()
    {
        var param = Expression.Parameter(typeof(T), "input");
        return Expression.Lambda<Func<T, string>>(NullSafetyExpression.Create(param, p => p.Call(nameof(ToString))), param).Compile();
    }

    private static Func<T, int?> MakeGetHashCode<T>()
    {
        var param = Expression.Parameter(typeof(T), "input");
        return Expression.Lambda<Func<T, int?>>(NullSafetyExpression.Create(param, p => p.Call(nameof(GetHashCode))), param).Compile();
    }

    private static Func<T, int> MakeGetHashCodeNotNull<T>()
        where T : struct
    {
        var param = Expression.Parameter(typeof(T), "input");
        return Expression.Lambda<Func<T, int>>(NullSafetyExpression.Create(param, p => p.Call(nameof(GetHashCode))), param).Compile();
    }

    [Fact]
    public static void NullCheck()
    {
        var stringPred = MakeNullCheck<string>();
        True(stringPred(null));
        False(stringPred(""));

        var intPred = MakeNullCheck<int>();
        False(intPred(default));

        var nullablePred = MakeNullCheck<int?>();
        True(nullablePred(default));
        False(nullablePred(0));

        var optionalPred = MakeNullCheck<Optional<string>>();
        True(optionalPred(Optional<string>.None));
        False(optionalPred(""));
    }

    [Fact]
    public static void NotNullCheck()
    {
        var stringPred = MakeNotNullCheck<string>();
        False(stringPred(null));
        True(stringPred(""));

        var intPred = MakeNotNullCheck<int>();
        True(intPred(default));

        var nullablePred = MakeNotNullCheck<int?>();
        False(nullablePred(default));
        True(nullablePred(0));

        var optionalPred = MakeNotNullCheck<Optional<string>>();
        False(optionalPred(Optional<string>.None));
        True(optionalPred(""));
    }

    [Fact]
    public static void NullSafetyToString()
    {
        var intToString = MakeToString<int>();
        Equal("42", intToString(42));

        var nullableToString = MakeToString<int?>();
        Equal("42", nullableToString(42));
        Null(nullableToString(default));

        var optionalToString = MakeToString<Optional<int>>();
        Equal("42", optionalToString(42));
        Null(optionalToString(Optional<int>.None));
    }

    [Fact]
    public static void NullSafetyGetHashCode()
    {
        var intHash = MakeGetHashCodeNotNull<int>();
        NotNull(intHash);

        var nullableHash = MakeGetHashCode<int?>();
        NotNull(nullableHash(42));
        Null(nullableHash(default));

        var optionalHash = MakeGetHashCode<Optional<string>>();
        NotNull(optionalHash(""));
        Null(optionalHash(Optional<string>.None));
    }

    private delegate ref int RefIntDelegate(TypedReference typedref);

    [Fact]
    public static void RefAnyValExpression()
    {
        var param = Expression.Parameter(typeof(TypedReference));
        var lambda = Expression.Lambda<RefIntDelegate>(param.RefAnyVal<int>(), param).Compile();
        var i = 10;
        Equal(10, lambda(__makeref(i)));
        lambda(__makeref(i)) = 20;
        Equal(20, i);
    }

    [Fact]
    public static void AndBuilder()
    {
        var expr = true.Quoted & false.Quoted;
        Equal(ExpressionType.And, expr.NodeType);
        Equal(ExpressionType.Constant, expr.Left.NodeType);
        Equal(ExpressionType.Constant, expr.Right.NodeType);
    }

    [Fact]
    public static void AssignToIndexer()
    {
        var indexer = Array.Empty<int>().Quoted.Property(typeof(IList<int>), "Item", 0.Quoted);
        var expr = indexer.Assign(42.Quoted);
        Equal(ExpressionType.Assign, expr.NodeType);
        Equal(ExpressionType.Constant, expr.Right.NodeType);
        Equal(ExpressionType.Index, expr.Left.NodeType);
        expr = indexer.AssignDefault();
        Equal(ExpressionType.Assign, expr.NodeType);
        Equal(ExpressionType.Default, expr.Right.NodeType);
        Equal(ExpressionType.Index, expr.Left.NodeType);
    }

    [Fact]
    public static void IndexerAccess()
    {
        var indexer = new List<int>().Quoted.Property("Item", 0.Quoted);
        NotEmpty(indexer.Arguments);
        Equal(ExpressionType.Constant, indexer.Arguments[0].NodeType);
    }

    [Fact]
    public static void AssignToVariable()
    {
        var expr = Expression.Parameter(typeof(long)).AssignDefault();
        Equal(ExpressionType.Assign, expr.NodeType);
        Equal(ExpressionType.Default, expr.Right.NodeType);
    }

    [Fact]
    public static void GotoLabel()
    {
        var label = Expression.Label();
        var expr = label.Break();
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Break, expr.Kind);

        expr = label.Continue();
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Continue, expr.Kind);

        expr = label.Goto();
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Goto, expr.Kind);

        expr = label.Return();
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Return, expr.Kind);

        label = Expression.Label(typeof(int));
        expr = label.Break(typeof(int).DefaultExpr);
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Break, expr.Kind);

        expr = label.Goto(42.Quoted);
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Goto, expr.Kind);

        expr = label.Return(42.Quoted);
        Equal(ExpressionType.Goto, expr.NodeType);
        Equal(GotoExpressionKind.Return, expr.Kind);

        var site = label.LandingSite(42.Quoted);
        Equal(ExpressionType.Label, site.NodeType);
        Equal(ExpressionType.Constant, site.DefaultValue?.NodeType);
    }

    [Fact]
    public static void ArrayElement()
    {
        var indexer = Array.Empty<int>().Quoted.ElementAt(1.Quoted);
        Equal(ExpressionType.Index, indexer.NodeType);
        Equal(ExpressionType.Constant, indexer.Object?.NodeType);
    }

    [Fact]
    public static void InvokeDelegate()
    {
        var expr = new Action(ArrayElement).Quoted.Invoke();
        Equal(ExpressionType.Invoke, expr.NodeType);
        Equal(ExpressionType.Constant, expr.Expression.NodeType);
    }

    [Fact]
    public static void BinaryOperations()
    {
        var expr = 42.Quoted >= 43.Quoted;
        Equal(ExpressionType.GreaterThanOrEqual, expr.NodeType);

        expr = 42.Quoted << 2.Quoted;
        Equal(ExpressionType.LeftShift, expr.NodeType);

        expr = 42.Quoted >> 2.Quoted;
        Equal(ExpressionType.RightShift, expr.NodeType);

        expr = 42.Quoted <= 43.Quoted;
        Equal(ExpressionType.LessThanOrEqual, expr.NodeType);

        expr = 42.Quoted % 43.Quoted;
        Equal(ExpressionType.Modulo, expr.NodeType);

        expr = 42.Quoted.NotEqual(43.Quoted);
        Equal(ExpressionType.NotEqual, expr.NodeType);

        expr = 42.Quoted ^ 43.Quoted;
        Equal(ExpressionType.ExclusiveOr, expr.NodeType);

        expr = 42.Quoted | 43.Quoted;
        Equal(ExpressionType.Or, expr.NodeType);

        expr = 42D.Quoted.Power(2D.Quoted);
        Equal(ExpressionType.Power, expr.NodeType);
    }

    [Fact]
    public static void UnaryOperators()
    {
        var expr = !true.Quoted;
        Equal(ExpressionType.Not, expr.NodeType);

        expr = +(-20).Quoted;
        Equal(ExpressionType.UnaryPlus, expr.NodeType);

        expr = "".Quoted.TryConvert<IEnumerable<char>>();
        Equal(ExpressionType.TypeAs, expr.NodeType);

        expr = new object().Quoted.Unbox<int>();
        Equal(ExpressionType.Unbox, expr.NodeType);
    }

    [Fact]
    public static void IncrementDecrement()
    {
        var variable = Expression.Parameter(typeof(long));

        var expr = variable.PreDecrementAssign();
        Equal(ExpressionType.PreDecrementAssign, expr.NodeType);

        expr = variable.PreIncrementAssign();
        Equal(ExpressionType.PreIncrementAssign, expr.NodeType);

        expr = variable.PostIncrementAssign();
        Equal(ExpressionType.PostIncrementAssign, expr.NodeType);

        expr = variable.PreIncrementAssign();
        Equal(ExpressionType.PreIncrementAssign, expr.NodeType);

        var index = Array.Empty<int>().Quoted.ElementAt(0.Quoted);
        expr = index.PreDecrementAssign();
        Equal(ExpressionType.PreDecrementAssign, expr.NodeType);

        expr = index.PreIncrementAssign();
        Equal(ExpressionType.PreIncrementAssign, expr.NodeType);

        expr = index.PostIncrementAssign();
        Equal(ExpressionType.PostIncrementAssign, expr.NodeType);

        expr = index.PreIncrementAssign();
        Equal(ExpressionType.PreIncrementAssign, expr.NodeType);
    }

    [Fact]
    public static void ThrowExceptionExpr()
    {
        var expr = typeof(Exception).New().Throw();
        Equal(typeof(void), expr.Type);
        Equal(ExpressionType.Throw, expr.NodeType);
    }

    [Fact]
    public static void NewString()
    {
        var expr = typeof(string).Quoted.New('a'.Quoted.Convert<object>(), 2.Quoted.Convert<object>());
        var lambda = Expression.Lambda<Func<object>>(expr).Compile();
        Equal("aa", lambda());
    }

    [Fact]
    public static void WithObject()
    {
        var expr = "abc".Quoted.With(obj =>
        {
            Equal(ExpressionType.Parameter, obj.NodeType);
            return obj.Property(nameof(string.Length));
        });
        True(expr.CanReduce);
        Equal(ExpressionType.Extension, expr.NodeType);
        Equal(typeof(int), expr.Type);
    }

    [Fact]
    public static void ForEachLoop()
    {
        var expr = new int[3].Quoted.ForEach((current, _, _) =>
        {
            Equal(typeof(int), current.Type);
            Equal(ExpressionType.MemberAccess, current.NodeType);
            Equal("Current", current.Member.Name);
            return current;
        });
        True(expr.CanReduce);
        Equal(ExpressionType.Extension, expr.NodeType);
        Equal(typeof(void), expr.Type);
    }

    [Fact]
    public static void ItemIndex()
    {
        const short indexValue = 10;
        var index = new ItemIndexExpression(indexValue.Quoted);
        False(index.IsFromEnd);
        Equal(ExpressionType.New, index.Reduce().NodeType);
        Equal(typeof(Index), index.Type);

        index = 42.Index(false);
        False(index.IsFromEnd);
        Equal(ExpressionType.New, index.Reduce().NodeType);
        Equal(typeof(Index), index.Type);

        var i = ^20;
        index = i.Quoted;
        True(index.IsFromEnd);
    }

    [Fact]
    public static void RangeOfIndicies()
    {
        var range = 20.Index(false).To(21);
        Equal(typeof(Range), range.Type);
        Equal(ExpressionType.New, range.Reduce().NodeType);

        range = new RangeExpression();
        Same(ItemIndexExpression.First, range.Start);
        Same(ItemIndexExpression.Last, range.End);

        range = (..^1).Quoted;
        Equal(typeof(Range), range.Type);
        Equal(ExpressionType.New, range.Reduce().NodeType);
    }

    [Fact]
    public static void CollectionAccess()
    {
        var parameter = Expression.Parameter(typeof(long[]));
        Delegate lambda = Expression.Lambda<Func<long[], long>>(parameter.ElementAt(0.Index(false)), parameter).Compile();
        Equal(42L, lambda.DynamicInvoke(new[] { 42L, 43L }));

        lambda = Expression.Lambda<Func<long[], long>>(new CollectionAccessExpression(parameter, typeof(Index).DefaultExpr), parameter).Compile();
        Equal(42L, lambda.DynamicInvoke(new[] { 42L, 43L }));

        lambda = Expression.Lambda<Func<long[], long>>(parameter.ElementAt(1.Index(true)), parameter).Compile();
        Equal(44L, lambda.DynamicInvoke(new[] { 42L, 43L, 44L }));

        parameter = Expression.Parameter(typeof(IList<long>));
        lambda = Expression.Lambda<Func<IList<long>, long>>(parameter.ElementAt(0.Index(false)), parameter).Compile();
        Equal(42L, lambda.DynamicInvoke(new[] { 42L, 43L }));

        lambda = Expression.Lambda<Func<IList<long>, long>>(parameter.ElementAt(1.Index(true)), parameter).Compile();
        Equal(43L, lambda.DynamicInvoke(new[] { 42L, 43L }));

        parameter = Expression.Parameter(typeof(List<long>));
        lambda = Expression.Lambda<Func<List<long>, long>>(parameter.ElementAt(0.Index(false)), parameter).Compile();
        Equal(42L, lambda.DynamicInvoke(new List<long> { 42L, 43L }));

        lambda = Expression.Lambda<Func<List<long>, long>>(parameter.ElementAt(1.Index(true)), parameter).Compile();
        Equal(43L, lambda.DynamicInvoke(new List<long> { 42L, 43L }));

        parameter = Expression.Parameter(typeof(string));
        lambda = Expression.Lambda<Func<string, char>>(parameter.ElementAt(1.Index(false)), parameter).Compile();
        Equal('b', lambda.DynamicInvoke("abc"));
    }

    [Fact]
    public static void ArraySlice()
    {
        var parameter = Expression.Parameter(typeof(long[]));
        var lambda = Expression.Lambda<Func<long[], long[]>>(parameter.Slice(1.Index(false), 0.Index(true)), parameter).Compile();
        Equal(new[] { 1L, 2L, 4L }[1..^0], lambda([1L, 2L, 4L]));
    }

    [Fact]
    public static void StringSlice()
    {
        var parameter = Expression.Parameter(typeof(string));
        var lambda = Expression.Lambda<Func<string, string>>(parameter.Slice(1.Index(false), 1.Index(true)), parameter).Compile();
        Equal("abcd"[1..^1], lambda("abcd"));

        lambda = Expression.Lambda<Func<string, string>>(parameter.Slice(typeof(Range).New(1.Index(false), 1.Index(true))), parameter).Compile();
        Equal("abcd"[1..^1], lambda("abcd"));
    }

    [Fact]
    public static void ListSlice()
    {
        var parameter = Expression.Parameter(typeof(List<long>));
        var lambda = Expression.Lambda<Func<List<long>, List<long>>>(parameter.Slice(1.Index(false), 1.Index(true)), parameter).Compile();
        Equal(new[] { 3L, 5L }, lambda([1L, 3L, 5L, 7L]));
    }

    [Fact]
    public static void NullCoalescingAssignmentOfValueType()
    {
        var parameter = Expression.Parameter(typeof(int));
        var lambda = Expression.Lambda<Func<int, int>>(parameter.NullCoalescingAssignment(10.Quoted), parameter).Compile();
        Equal(0, lambda(0));
        Equal(42, lambda(42));
    }

    [Fact]
    public static void NullCoalescingAssignmentOfNullableValueType()
    {
        var parameter = Expression.Parameter(typeof(int?));
        var lambda = Expression.Lambda<Func<int?, int>>(parameter.NullCoalescingAssignment(new int?(10).Quoted).Convert<int>(), parameter).Compile();
        Equal(0, lambda(0));
        Equal(10, lambda(null));
        Equal(42, lambda(42));
    }

    [Fact]
    public static void NullCoalescingAssignmentOfVariable()
    {
        var parameter = Expression.Parameter(typeof(string));
        var lambda = Expression.Lambda<Func<string, string>>(parameter.NullCoalescingAssignment(string.Empty.Quoted), parameter).Compile();
        Equal(string.Empty, lambda(null));
        Equal("Hello, world!", lambda("Hello, world!"));
    }

    [Fact]
    public static void NullCoalescingAssignmentOfArrayElement()
    {
        var parameter = Expression.Parameter(typeof(string[]));
        var lambda = Expression.Lambda<Action<string[]>>(parameter.ElementAt(0.Quoted).NullCoalescingAssignment(string.Empty.Quoted), parameter).Compile();
        string[] array = { null };
        lambda(array);
        Equal(string.Empty, array[0]);

        array[0] = "Hello, world!";
        lambda(array);
        Equal("Hello, world!", array[0]);
    }

    [Fact]
    public static void NullCoalescingAssignmentOfArrayElement2()
    {
        string[] array = { null };
        string[] GetEmptyArray() => array;
        var parameter = Expression.Parameter(typeof(Func<string[]>));
        var lambda = Expression.Lambda<Action<Func<string[]>>>(parameter.Invoke().ElementAt(0.Quoted).NullCoalescingAssignment(string.Empty.Quoted), parameter).Compile();
        lambda(GetEmptyArray);
        Equal(string.Empty, array[0]);

        array[0] = "Hello, world!";
        lambda(GetEmptyArray);
        Equal("Hello, world!", array[0]);
    }

    [Fact]
    public static void ConvertToNullable()
    {
        var lambda = Expression.Lambda<Func<int?>>(2.Quoted.Nullable).Compile();
        Equal(2, lambda());

        var lambda2 = Expression.Lambda<Func<int?>>(new int?(2).Quoted.Nullable).Compile();
        Equal(2, lambda2());

        var lambda3 = Expression.Lambda<Func<string>>("Hello, world!".Quoted.Nullable).Compile();
        Equal("Hello, world!", lambda3());
    }

    [Fact]
    public static void ConvertToOptional()
    {
        var lambda = Expression.Lambda<Func<Optional<int>>>(2.Quoted.Optional).Compile();
        Equal(2, lambda());
    }

    [Fact]
    public static void ConvertToResult()
    {
        var parameter = Expression.Parameter(typeof(string));
        var methodCall = Expression.Call(typeof(int), nameof(int.Parse), [], parameter);
        var lambda = Expression.Lambda<Func<string, Result<int>>>(methodCall.AsResult(), parameter).Compile();

        Equal(42, lambda("42"));
        False(lambda("ab").IsSuccessful);
        Throws<FormatException>(() => lambda("ab").Value);
    }

    [Fact]
    [Obsolete]
    public static void CachedBindingRegression()
    {
        BinaryExpression expr1 = 42.Quoted.AsDynamic() > 2;
        BinaryExpression expr2 = 43.Quoted.AsDynamic() > 3;
        BinaryExpression expr3 = 43L.Quoted.AsDynamic() > 3L;
        NotEqual(expr1.Right, expr2.Right);
        NotEqual(expr2, expr3);
    }

    [Fact]
    [Obsolete]
    public static void LateBindConstant()
    {
        object value = 42.Quoted;
        BinaryExpression expr = 43.Quoted.AsDynamic() > value;
        IsType<ConstantExpression>(expr.Right);
    }

    [Fact]
    public static void EarlyBindConstant()
    {
        var expr = 43.Quoted > 42.Quoted;
        IsType<ConstantExpression>(expr.Right);
    }

    [Fact]
    [Obsolete]
    public static void LateBindMetaConstant()
    {
        dynamic right = 42.Quoted.AsDynamic();
        BinaryExpression expr = 43.Quoted.AsDynamic() > right;
        IsType<ConstantExpression>(expr.Right);
    }

    [Fact]
    [Obsolete]
    public static void DynamicMethodCallExpr()
    {
        MethodCallExpression expr = 43.Quoted.AsDynamic().ToString(InvariantCulture);
        IsType<ConstantExpression>(expr.Object);
    }

    [Fact]
    [Obsolete]
    public static void DynamicMemberGetter()
    {
        MemberExpression expr = "Hello, world!".Quoted.AsDynamic().Length;
        IsType<ConstantExpression>(expr.Expression);
    }

    [Fact]
    [Obsolete]
    public static void DynamicArrayGetElement()
    {
        IndexExpression expr = Array.Empty<int>().Quoted.AsDynamic()[1];
        IsType<ConstantExpression>(expr.Object);
    }

    [Fact]
    [Obsolete]
    public static void DynamicListGetElement()
    {
        IndexExpression expr = ImmutableList<int>.Empty.Quoted.AsDynamic()[1];
        IsType<ConstantExpression>(expr.Object);
    }

    [Fact]
    [Obsolete]
    public static void DynamicUnaryOperator()
    {
        UnaryExpression expr = ~42.Quoted.AsDynamic();
        IsType<ConstantExpression>(expr.Operand);
    }

    [Fact]
    [Obsolete]
    public static void DynamicConvertOperator()
    {
        dynamic result = 42.Quoted.AsDynamic();
        Throws<NotSupportedException>(() => (long)result);
    }

    [Fact]
    public static void InitExpression()
    {
        MemberInitExpression initialization = typeof(UriBuilder).New().Init(new()
            {
                { nameof(UriBuilder.Host), "localhost".Quoted },
                { nameof(UriBuilder.Scheme), Uri.UriSchemeHttps.Quoted }
            });

        Contains(initialization.Bindings, static item => nameof(UriBuilder.Host) == item.Member.Name);
        Contains(initialization.Bindings, static item => nameof(UriBuilder.Scheme) == item.Member.Name);
    }

    private record RecordClass(int A);

    [Fact]
    public static void MutateRecordClass1()
    {
        var mut = typeof(RecordClass).New(42.Quoted).With(new MemberBindings
        {
            [nameof(RecordClass.A)] = 52.Quoted,
        });

        Contains(mut.Bindings, static item => nameof(RecordClass.A) == item.Member.Name);
        Equal(typeof(RecordClass), mut.Reduce().Type);
    }

    [Fact]
    public static void MutateRecordClass2()
    {
        var constructExpr = typeof(RecordClass).New(42.Quoted);
        var bindings = new MemberBindings
        {
            [nameof(RecordClass.A)] = 52.Quoted,
        };

        MutationExpression mut = MutationExpression.Create(constructExpr, bindings.Bind(constructExpr.Type));

        Contains(mut.Bindings, static item => nameof(RecordClass.A) == item.Member.Name);
        Equal(typeof(RecordClass), mut.Reduce().Type);
    }

    private record struct RecordStruct(int A);

    [Fact]
    public static void MutateRecordStruct()
    {
        var mut = typeof(RecordStruct).New(42.Quoted).With(new MemberBindings
        {
            [nameof(RecordStruct.A)] = 52.Quoted,
        });

        Contains(mut.Bindings, static item => nameof(RecordStruct.A) == item.Member.Name);
        Equal(typeof(RecordStruct), mut.Reduce().Type);
    }

    [Fact]
    public static void MutateRegularStruct()
    {
        var mut = typeof(Net.Cluster.Consensus.Raft.Result<bool>).New().With(new MemberBindings
        {
            [nameof(Net.Cluster.Consensus.Raft.Result<>.Value)] = false.Quoted,
        });

        Contains(mut.Bindings, static item => nameof(Net.Cluster.Consensus.Raft.Result<>.Value) == item.Member.Name);
        Equal(typeof(Net.Cluster.Consensus.Raft.Result<bool>), mut.Reduce().Type);
    }

    [Theory]
    [InlineData(typeof(byte), typeof(BinaryExpression))]
    [InlineData(typeof(ushort), typeof(BinaryExpression))]
    [InlineData(typeof(uint), typeof(BinaryExpression))]
    [InlineData(typeof(ulong), typeof(BinaryExpression))]
    [InlineData(typeof(sbyte), typeof(UnaryExpression))]
    [InlineData(typeof(short), typeof(UnaryExpression))]
    [InlineData(typeof(int), typeof(UnaryExpression))]
    [InlineData(typeof(long), typeof(UnaryExpression))]
    [InlineData(typeof(nint), typeof(MethodCallExpression))]
    [InlineData(typeof(nuint), typeof(MethodCallExpression))]
    [InlineData(typeof(Int128), typeof(MethodCallExpression))]
    [InlineData(typeof(UInt128), typeof(MethodCallExpression))]
    public static void UnsignedRightShift(Type primitiveType, Type expressionType)
    {
        var expr = new UnsignedRightShiftExpression(primitiveType.DefaultExpr, 2.Quoted);
        IsAssignableFrom<DefaultExpression>(expr.Left);
        IsAssignableFrom<ConstantExpression>(expr.Right);
        True(expr.Method.IsStatic);
        
        var reduced = expr.Reduce();
        IsAssignableFrom(expressionType, reduced);
        Same(primitiveType, reduced.Type);
    }

    private class IndexIndexerBase
    {
        public int this[Index index] => index.IsFromEnd ? -index.Value : index.Value;
    }

    private sealed class DerivedIntIndexerOnly : IndexIndexerBase
    {
        public int this[int index] => index + 100;
    }

    private sealed class OverloadedIndexersCollection
    {
        public int Count => 10;

        public int this[int index] => index + 100;

        public int this[Index index] => index.GetOffset(Count) + 200;

        public int this[string key] => key.Length;
    }

    private sealed class StringAndIntIndexerCollection
    {
        public int Count => 5;

        public int this[string key] => key.Length;

        public int this[int index] => index * 10;
    }

    private sealed class WriteOnlyIndexerCollection
    {
        public int Count => 5;

        public int this[int index]
        {
            set { }
        }
    }

    private sealed class WriteOnlyCountCollection
    {
        public int Count
        {
            set { }
        }

        public int this[int index] => index;
    }

    [Fact]
    public static void CollectionAccessOverloadedAndExplicitIndexers()
    {
        var overloadedParam = Expression.Parameter(typeof(OverloadedIndexersCollection));
        var overloadedLambda = Expression.Lambda<Func<OverloadedIndexersCollection, int>>(
            overloadedParam.ElementAt(1.Index(true)),
            overloadedParam).Compile();
        Equal(209, overloadedLambda(new OverloadedIndexersCollection()));

        var derivedParam = Expression.Parameter(typeof(DerivedIntIndexerOnly));
        var derivedLambda = Expression.Lambda<Func<DerivedIntIndexerOnly, int>>(
            derivedParam.ElementAt(3.Index(true)),
            derivedParam).Compile();
        Equal(-3, derivedLambda(new DerivedIntIndexerOnly()));

        var stringAndIntParam = Expression.Parameter(typeof(StringAndIntIndexerCollection));
        var stringAndIntLambda = Expression.Lambda<Func<StringAndIntIndexerCollection, int>>(
            stringAndIntParam.ElementAt(2.Index(true)),
            stringAndIntParam).Compile();
        Equal(30, stringAndIntLambda(new StringAndIntIndexerCollection()));
    }

    [Fact]
    public static void CollectionAccessNarrowIntegerIndex()
    {
        const short shortIndex = 1;
        var arrayParam = Expression.Parameter(typeof(long[]));
        var arrayLambda = Expression.Lambda<Func<long[], long>>(
            arrayParam.ElementAt(new ItemIndexExpression(shortIndex.Quoted)),
            arrayParam).Compile();
        Equal(20L, arrayLambda([10L, 20L, 30L]));

        const byte byteIndex = 2;
        var listParam = Expression.Parameter(typeof(List<long>));
        var listLambda = Expression.Lambda<Func<List<long>, long>>(
            listParam.ElementAt(new ItemIndexExpression(byteIndex.Quoted)),
            listParam).Compile();
        Equal(30L, listLambda([10L, 20L, 30L]));
    }

    [Fact]
    public static void CollectionAccessSingleEvaluationAndVisit()
    {
        var calls = 0;
        Func<List<int>> factory = () =>
        {
            calls++;
            return [10, 20, 30];
        };

        var callExpr = Expression.Invoke(Expression.Constant(factory));
        var accessExpr = callExpr.ElementAt(1.Index(true));
        var lambda = Expression.Lambda<Func<int>>(accessExpr).Compile();
        Equal(30, lambda());
        Equal(1, calls);

        var replacementParam = Expression.Parameter(typeof(List<int>));
        var visited = new ReplacingVisitor(callExpr, replacementParam).Visit(accessExpr);
        var visitedAccess = IsType<CollectionAccessExpression>(visited);
        Same(replacementParam, visitedAccess.Collection);
        Same(accessExpr.Index, visitedAccess.Index);
        Same(accessExpr, new ReplacingVisitor(callExpr, callExpr).Visit(accessExpr));
    }

    [Fact]
    public static unsafe void CollectionAccessPointerArrayAndInvalidInputs()
    {
        var ptrParam = Expression.Parameter(typeof(int*[]));
        var ptrAccess = ptrParam.ElementAt(0.Index(false));
        Equal(typeof(int*), ptrAccess.Type);
        Equal(typeof(int*), ptrAccess.Reduce().Type);

        Throws<ArgumentException>(() => new CollectionAccessExpression(Expression.Parameter(typeof(long[,])), 0.Index(false)));
        Throws<ArgumentException>(() => new CollectionAccessExpression(Expression.Parameter(typeof(WriteOnlyIndexerCollection)), 0.Index(false)));
        Throws<ArgumentException>(() => new CollectionAccessExpression(Expression.Parameter(typeof(WriteOnlyCountCollection)), 0.Index(false)));
        Throws<ArgumentException>(() => new CollectionAccessExpression(Expression.Parameter(typeof(long[])), 0.Quoted));
    }

    private sealed class ReplacingVisitor(Expression target, Expression replacement) : ExpressionVisitor
    {
        public override Expression Visit(Expression node)
            => ReferenceEquals(node, target) ? replacement : base.Visit(node);
    }

    private class RangeSliceBase
    {
        public int[] Slice(Range range) => [range.Start.Value, range.End.Value];
    }

    private sealed class DerivedIntSliceOnly : RangeSliceBase
    {
        public int[] Slice(int start, int length) => [start + 100, length + 100];
    }

    private sealed class OverloadedSliceCollection
    {
        public int Count => 10;

        public int[] Slice(int start, int length) => [start + 100, length + 100];

        public int[] Slice(Range range) => [range.Start.GetOffset(Count) + 200, range.End.GetOffset(Count) + 200];
    }

    [Fact]
    public static unsafe void SliceOverloadedAndPointerTests()
    {
        var overloadedParam = Expression.Parameter(typeof(OverloadedSliceCollection));
        var overloadedLambda = Expression.Lambda<Func<OverloadedSliceCollection, int[]>>(
            overloadedParam.Slice(1.Index(false), 1.Index(true)),
            overloadedParam).Compile();
        Equal([201, 209], overloadedLambda(new OverloadedSliceCollection()));

        var derivedParam = Expression.Parameter(typeof(DerivedIntSliceOnly));
        var derivedLambda = Expression.Lambda<Func<DerivedIntSliceOnly, int[]>>(
            derivedParam.Slice(2.Index(false), 3.Index(false)),
            derivedParam).Compile();
        Equal([2, 3], derivedLambda(new DerivedIntSliceOnly()));

        Throws<ArgumentException>(() => new SliceExpression(Expression.Parameter(typeof(int*[])), new RangeExpression()));
    }

    [Fact]
    public static void ItemIndexValidation()
    {
        Throws<ArgumentNullException>(() => new ItemIndexExpression(null!));
        Throws<ArgumentException>(() => new ItemIndexExpression(DayOfWeek.Monday.Quoted));
    }

    [Fact]
    public static void NullSafetyNonParameterAndUpdateTests()
    {
        var calls = 0;
        Func<string> getString = () =>
        {
            calls++;
            return "abc";
        };

        var safeRef = NullSafetyExpression.Create(
            Expression.Invoke(Expression.Constant(getString)),
            p => p.Property(nameof(string.Length)));
        Same(safeRef, safeRef.Update(safeRef.Body));
        var compiledRef = Expression.Lambda<Func<int?>>(safeRef).Compile();
        Equal(3, compiledRef());
        Equal(1, calls);

        var updatedRef = safeRef.Update(safeRef.Target.Property(nameof(string.Length)) + 1.Quoted);
        Equal(4, Expression.Lambda<Func<int?>>(updatedRef).Compile()());

        Func<int> getInt = () => 41;
        var safeVal = NullSafetyExpression.Create(
            Expression.Invoke(Expression.Constant(getInt)),
            p => p + 1.Quoted);
        Equal(42, Expression.Lambda<Func<int>>(safeVal).Compile()());

        var voidCalls = 0;
        Action<string> track = _ => voidCalls++;
        var strParam = Expression.Parameter(typeof(string));
        var voidSafe = NullSafetyExpression.Create(
            strParam,
            p => Expression.Invoke(Expression.Constant(track), p));
        Equal(typeof(void), voidSafe.Type);
        var voidLambda = Expression.Lambda<Action<string>>(voidSafe, strParam).Compile();
        voidLambda(null!);
        Equal(0, voidCalls);
        voidLambda("x");
        Equal(1, voidCalls);
    }

    private sealed class TrackedBox
    {
        private string value;
        public int GetterCalls;
        public int SetterCalls;

        public string Value
        {
            get
            {
                GetterCalls++;
                return value;
            }
            set
            {
                SetterCalls++;
                this.value = value;
            }
        }
    }

    [Fact]
    public static void NullCoalescingAssignmentSingleEvalAndNoRedundantWrite()
    {
        var box = new TrackedBox { Value = "existing" };
        box.GetterCalls = 0;
        box.SetterCalls = 0;

        var factoryCalls = 0;
        Func<TrackedBox> getBox = () =>
        {
            factoryCalls++;
            return box;
        };

        var assignExpr = Expression.Property(Expression.Invoke(Expression.Constant(getBox)), nameof(TrackedBox.Value))
            .NullCoalescingAssignment("fallback".Quoted);
        var lambda = Expression.Lambda<Func<string>>(assignExpr).Compile();

        Equal("existing", lambda());
        Equal(1, factoryCalls);
        Equal(1, box.GetterCalls);
        Equal(0, box.SetterCalls);

        box.Value = null;
        box.GetterCalls = 0;
        box.SetterCalls = 0;
        factoryCalls = 0;

        Equal("fallback", lambda());
        Equal(1, factoryCalls);
        Equal(1, box.GetterCalls);
        Equal(1, box.SetterCalls);
        Equal("fallback", box.Value);
    }

    private readonly struct CustomShift(int value)
    {
        public int Value { get; } = value;

        public static CustomShift operator >>>(CustomShift left, int right) => new(left.Value >>> right);
    }

    [Fact]
    public static void UnsignedRightShiftCompileAndCustomOperator()
    {
        var intParam = Expression.Parameter(typeof(int));
        var shiftExpr = new UnsignedRightShiftExpression(intParam, 1.Quoted);
        Equal(typeof(int), shiftExpr.Type);
        var intLambda = Expression.Lambda<Func<int, int>>(shiftExpr, intParam).Compile();
        Equal(-1 >>> 1, intLambda(-1));

        var customParam = Expression.Parameter(typeof(CustomShift));
        var customShiftExpr = new UnsignedRightShiftExpression(customParam, 2.Quoted);
        Equal(typeof(CustomShift), customShiftExpr.Type);
        var customLambda = Expression.Lambda<Func<CustomShift, CustomShift>>(customShiftExpr, customParam).Compile();
        Equal(-1 >>> 2, customLambda(new CustomShift(-1)).Value);
    }

    [Fact]
    public static void WriteLineNarrowIntegerAndVisit()
    {
        const short value = 42;
        var writeExpr = WriteLineExpression.Out(value.Quoted);
        var reduced = writeExpr.Reduce();
        IsAssignableFrom<MethodCallExpression>(reduced);

        var param = Expression.Parameter(typeof(short));
        var expr = WriteLineExpression.Out(param);
        var replacement = Expression.Parameter(typeof(int));
        var visited = new ReplacingVisitor(param, replacement).Visit(expr);
        IsType<WriteLineExpression>(visited);

        Throws<ArgumentNullException>(() => WriteLineExpression.Out(null!));
        Throws<ArgumentException>(() => WriteLineExpression.Out(Expression.Empty()));
    }

    [Fact]
    public static void CheckedMultiplyOperator()
    {
        var x = Expression.Parameter(typeof(int));
        var y = Expression.Parameter(typeof(int));
        var mul = checked(x * y);
        Equal(ExpressionType.MultiplyChecked, mul.NodeType);
        var lambda = Expression.Lambda<Func<int, int, int>>(mul, x, y).Compile();
        Equal(6, lambda(2, 3));
        Throws<OverflowException>(() => lambda(int.MaxValue, 2));
    }
}