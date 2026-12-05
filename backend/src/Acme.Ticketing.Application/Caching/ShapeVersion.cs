using System.Buffers.Text;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// A short hash of a type's structure: property names and types, recursively through records and collections (research R105,
/// FR-1113). Adding, removing, renaming or retyping a property changes it, so a rollout never reads an answer written in another
/// shape. Computed once per type. The value has no <c>|</c>, which separates it from the token and the JSON.
/// </summary>
public static class ShapeVersion
{
    private static readonly ConcurrentDictionary<Type, string> Versions = new();

    public static string Of<T>() => Of(typeof(T));

    public static string Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Versions.GetOrAdd(type, static t =>
        {
            var structure = Describe(t, []);
            return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(structure)).AsSpan(0, 8));
        });
    }

    private static string Describe(Type type, HashSet<Type> path)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return Describe(inner, path) + "?";
        }

        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
            || type == typeof(DateTimeOffset) || type == typeof(DateTime) || type == typeof(TimeSpan) || type == typeof(object))
        {
            return type.FullName ?? type.Name;
        }

        var dictionary = type.GetInterfaces().Concat([type]).FirstOrDefault(i => i.IsGenericType
            && i.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>)));
        if (dictionary is not null)
        {
            var arguments = dictionary.GetGenericArguments();
            return "{" + Describe(arguments[0], path) + "," + Describe(arguments[1], path) + "}";
        }

        if (type.IsArray)
        {
            return "[" + Describe(type.GetElementType()!, path) + "]";
        }

        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type) && type.IsGenericType)
        {
            return "[" + Describe(type.GetGenericArguments()[0], path) + "]";
        }

        if (!path.Add(type))
        {
            return "~" + type.Name;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.CanRead)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => p.Name + ":" + Describe(p.PropertyType, path));
        path.Remove(type);
        return type.Name + "(" + string.Join(';', properties) + ")";
    }
}
