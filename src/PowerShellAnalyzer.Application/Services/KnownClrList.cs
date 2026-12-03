using System.Collections;

namespace PowerShellAnalyzer.Application.Services;

public static class KnownClrList
{
    // Exact framework types only: IList on a custom type can call application code.
    public static Type? GetElementType(Type type) => type == typeof(ArrayList) ? typeof(object) :
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;
}
