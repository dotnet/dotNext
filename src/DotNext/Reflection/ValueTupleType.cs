using System.Runtime.CompilerServices;

namespace DotNext.Reflection;

/// <summary>
/// Provides value tuple discovery.
/// </summary>
public static class ValueTupleType
{
    /// <summary>
    /// Provides reflection for the value tuples.
    /// </summary>
    /// <param name="type">The type to reflect.</param>
    extension(Type type)
    {
        /// <summary>
        /// Gets a value indicating that the type is a value tuple type.
        /// </summary>
        public bool IsValueTuple
        {
            get
            {
                var tupleType = typeof(ValueTuple);
                return type.IsValueType
                       && typeof(ITuple).IsAssignableFrom(type)
                       && tupleType.Assembly == type.Assembly
                       && tupleType.Namespace == type.Namespace;
            }
        }
    }
}