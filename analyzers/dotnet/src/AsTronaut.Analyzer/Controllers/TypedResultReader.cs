using AsTronaut.Analyzer.Ir;
using AsTronaut.Analyzer.SchemaInference;
using Microsoft.CodeAnalysis;

namespace AsTronaut.Analyzer.Controllers;

public static class TypedResultReader
{
    public static List<ResponseInfo>? TryRead(ITypeSymbol returnType, TypeToSchema mapper)
    {
        var type = returnType;
        if (type is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments.Length: 1 } task)
        {
            type = task.TypeArguments[0];
        }
        if (type is not INamedTypeSymbol named || !IsHttpResult(named)) return null;

        var candidates = named.Name == "Results"
            ? named.TypeArguments.OfType<INamedTypeSymbol>()
            : new[] { named };

        var responses = new List<ResponseInfo>();
        foreach (var candidate in candidates)
        {
            var response = Map(candidate, mapper);
            if (response is not null) responses.Add(response);
        }
        return responses.Count > 0 ? HttpResultConventions.Dedup(responses) : null;
    }

    private static bool IsHttpResult(INamedTypeSymbol type) =>
        type.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Http.HttpResults";

    private static ResponseInfo? Map(INamedTypeSymbol type, TypeToSchema mapper)
    {
        var name = type.Name.EndsWith("HttpResult", StringComparison.Ordinal)
            ? type.Name.Substring(0, type.Name.Length - "HttpResult".Length)
            : type.Name;
        var isFile = name is "FileContent" or "FileStream" or "PhysicalFile" or "VirtualFile";
        var status = isFile ? 200 : HttpResultConventions.StatusByName(name);
        if (status is null) return null;

        var response = new ResponseInfo
        {
            Status = status.Value,
            Description = ResponseTypeReader.DescribeStatusPublic(status.Value),
        };
        if (isFile)
        {
            response.Schema = HttpResultConventions.BinarySchema();
            response.ContentType = "application/octet-stream";
        }
        else if (type.TypeArguments.Length == 1)
        {
            response.Schema = mapper.Map(type.TypeArguments[0]);
            response.ContentType = "application/json";
        }
        return response;
    }
}
