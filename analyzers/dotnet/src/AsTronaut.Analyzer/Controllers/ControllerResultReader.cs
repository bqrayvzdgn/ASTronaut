using AsTronaut.Analyzer.Ir;
using AsTronaut.Analyzer.SchemaInference;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsTronaut.Analyzer.Controllers;

public static class ControllerResultReader
{
    public static List<ResponseInfo>? TryRead(IMethodSymbol method, Compilation compilation, TypeToSchema mapper)
    {
        if (method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not MethodDeclarationSyntax decl)
        {
            return null;
        }
        var model = compilation.GetSemanticModel(decl.SyntaxTree);

        var exprs = new List<ExpressionSyntax>();
        if (decl.ExpressionBody?.Expression is { } arrow) exprs.Add(arrow);
        if (decl.Body is { } body)
        {
            var returns = body
                .DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .OfType<ReturnStatementSyntax>();
            foreach (var ret in returns)
            {
                if (ret.Expression is { } e) exprs.Add(e);
            }
        }
        if (exprs.Count == 0) return null;

        var context = new Context(model, mapper, decl);
        foreach (var expr in exprs)
        {
            CollectResults(expr, context);
        }
        if (context.Responses.Count == 0) return null;

        if (!context.Responses.Any(r => r.Status < 400) && SuccessType(method, context) is { } successType)
        {
            context.Responses.Add(new ResponseInfo
            {
                Status = 200,
                Description = ResponseTypeReader.DescribeStatusPublic(200),
                Schema = mapper.Map(successType),
                ContentType = "application/json",
            });
        }
        return HttpResultConventions.Dedup(context.Responses);
    }

    private sealed class Context(SemanticModel model, TypeToSchema mapper, MethodDeclarationSyntax method)
    {
        public SemanticModel Model { get; } = model;
        public TypeToSchema Mapper { get; } = mapper;
        public MethodDeclarationSyntax Method { get; } = method;
        public List<ResponseInfo> Responses { get; } = new();
        public List<ExpressionSyntax> Unresolved { get; } = new();
        public HashSet<ISymbol> VisitedLocals { get; } = new(SymbolEqualityComparer.Default);
    }

    private static ITypeSymbol? SuccessType(IMethodSymbol method, Context context)
    {
        if (context.Unresolved.Count == 0) return null;

        var declared = method.ReturnType;
        if (declared is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments.Length: 1 } task)
        {
            declared = task.TypeArguments[0];
        }
        if (ActionResultValue(declared) is { } value) return value;
        if (declared.SpecialType != SpecialType.System_Void
            && declared.Name is not ("Task" or "ValueTask")
            && !IsResultType(declared))
        {
            return declared;
        }

        return context.Unresolved
            .Select(e => ActionResultValue(context.Model.GetTypeInfo(e).Type))
            .FirstOrDefault(t => t is not null);
    }

    private static ITypeSymbol? ActionResultValue(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "ActionResult", TypeArguments.Length: 1 } named
            ? named.TypeArguments[0]
            : null;

    private static bool IsResultType(ITypeSymbol type) =>
        type.AllInterfaces.Append(type as INamedTypeSymbol)
            .Any(i => i?.Name is "IActionResult" or "IResult" or "IConvertToActionResult");

    private static void CollectResults(ExpressionSyntax expr, Context context)
    {
        switch (expr)
        {
            case AwaitExpressionSyntax aw:
                CollectResults(aw.Expression, context);
                return;
            case ParenthesizedExpressionSyntax paren:
                CollectResults(paren.Expression, context);
                return;
            case ConditionalExpressionSyntax cond:
                CollectResults(cond.WhenTrue, context);
                CollectResults(cond.WhenFalse, context);
                return;
            case SwitchExpressionSyntax sw:
                foreach (var arm in sw.Arms) CollectResults(arm.Expression, context);
                return;
            case ThrowExpressionSyntax:
            case LiteralExpressionSyntax:
                return;
        }

        var before = context.Responses.Count;
        if (expr is InvocationExpressionSyntax inv) CollectInvocation(inv, context);
        else if (expr is IdentifierNameSyntax name) CollectLocal(name, context);

        if (context.Responses.Count == before) context.Unresolved.Add(expr);
    }

    private static void CollectLocal(IdentifierNameSyntax name, Context context)
    {
        if (context.Model.GetSymbolInfo(name).Symbol is not ILocalSymbol local) return;
        if (!IsResultType(local.Type) || !context.VisitedLocals.Add(local)) return;

        foreach (var node in context.Method.DescendantNodes())
        {
            var value = node switch
            {
                VariableDeclaratorSyntax v when SymbolEqualityComparer.Default.Equals(
                    context.Model.GetDeclaredSymbol(v), local) => v.Initializer?.Value,
                AssignmentExpressionSyntax a when SymbolEqualityComparer.Default.Equals(
                    context.Model.GetSymbolInfo(a.Left).Symbol, local) => a.Right,
                _ => null,
            };
            if (value is not null) CollectResults(value, context);
        }
    }

    private static void CollectInvocation(InvocationExpressionSyntax inv, Context context)
    {
        if (context.Model.GetSymbolInfo(inv).Symbol is IMethodSymbol sym && IsResultFactory(sym.ContainingType))
        {
            var response = HttpResultConventions.Map(sym.Name, inv, context.Model, context.Mapper);
            if (response is not null) context.Responses.Add(response);
            return;
        }

        foreach (var arg in inv.ArgumentList.Arguments)
        {
            if (arg.Expression is AnonymousFunctionExpressionSyntax lambda)
            {
                CollectLambdaResults(lambda, context);
            }
            else if (arg.Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax)
            {
                CollectMethodGroup(arg.Expression, context);
            }
        }
    }

    private static void CollectMethodGroup(ExpressionSyntax expr, Context context)
    {
        var info = context.Model.GetSymbolInfo(expr);
        var sym = info.Symbol as IMethodSymbol ?? info.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
        if (sym is null || !IsResultFactory(sym.ContainingType)) return;

        ITypeSymbol? valueType = null;
        if (context.Model.GetTypeInfo(expr).ConvertedType is INamedTypeSymbol { DelegateInvokeMethod.Parameters.Length: 1 } del)
        {
            valueType = del.DelegateInvokeMethod.Parameters[0].Type;
        }

        var response = HttpResultConventions.MapMethodGroup(sym.Name, valueType, context.Mapper);
        if (response is not null) context.Responses.Add(response);
    }

    private static void CollectLambdaResults(AnonymousFunctionExpressionSyntax lambda, Context context)
    {
        if (lambda.ExpressionBody is { } expressionBody)
        {
            CollectResults(expressionBody, context);
            return;
        }
        if (lambda.Block is not { } block) return;

        var returns = block
            .DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax)
            .OfType<ReturnStatementSyntax>();
        foreach (var ret in returns)
        {
            if (ret.Expression is { } e) CollectResults(e, context);
        }
    }

    private static bool IsResultFactory(INamedTypeSymbol? type) =>
        type?.ToDisplayString() is "Microsoft.AspNetCore.Mvc.ControllerBase"
            or "Microsoft.AspNetCore.Mvc.Controller"
            or "Microsoft.AspNetCore.Http.Results"
            or "Microsoft.AspNetCore.Http.TypedResults";
}
