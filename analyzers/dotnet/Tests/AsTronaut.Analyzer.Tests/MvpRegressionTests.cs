using AsTronaut.Analyzer.Tests.Support;
using Xunit;

namespace AsTronaut.Analyzer.Tests;

public class MvpRegressionTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        namespace Demo;

        public class Item { public int Id { get; set; } }

        """;

    [Fact]
    public void MethodRoute_IsCombinedWithClassRoute()
    {
        var result = TestCompilation.Walk(Usings + """
            [Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet, Route("featured")]
                public Item Featured() => new();

                [Route("search"), HttpPost]
                public Item Search() => new();
            }
            """);

        result.Route("GET", "/items/featured");
        result.Route("POST", "/items/search");
    }

    [Fact]
    public void ClassRoute_IsInheritedFromGenericBase()
    {
        var result = TestCompilation.Walk(Usings + """
            [Route("api/[controller]")]
            public abstract class Crud<T> : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<T> Get(int id) => default!;
            }

            public class ItemsController : Crud<Item> { }
            """);

        result.Route("GET", "/api/Items/{id}");
    }

    [Theory]
    [InlineData("[HttpGet, ProducesResponseType(404)] public ActionResult<Item> Get() => new Item();")]
    [InlineData("[HttpGet] public ActionResult<Item> Get() { Item? i = null; if (i is null) return NotFound(); return i; }")]
    [InlineData("[HttpGet] public IActionResult Get() { var r = Ok(new Item()); if (r is null) return NotFound(); return r; }")]
    [InlineData("[HttpGet] public Results<Ok<Item>, NotFound> Get() => default!;")]
    [InlineData("[HttpGet] public IResult Get() { if (Id == 0) return TypedResults.NotFound(); return Results.Ok(new Item()); } private int Id => 0;")]
    public void SuccessAndErrorResponses_AreBothKept(string action)
    {
        var result = TestCompilation.Walk(Usings + $$"""
            [Route("items")]
            public class ItemsController : ControllerBase
            {
                {{action}}
            }
            """);

        var responses = result.Route("GET", "/items").Responses!;
        Assert.Equal(new[] { 200, 404 }, responses.Select(r => r.Status).OrderBy(s => s));
        Assert.Equal("Item", responses.Single(r => r.Status == 200).Schema.RefName);
    }

    [Fact]
    public void ReturnInsideLambda_IsNotAnActionResult()
    {
        var result = TestCompilation.Walk(Usings + """
            [Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet]
                public IActionResult Get()
                {
                    System.Func<int> f = () => { return 1; };
                    return NoContent();
                }
            }
            """);

        var response = Assert.Single(result.Route("GET", "/items").Responses!);
        Assert.Equal(204, response.Status);
    }

    [Fact]
    public void RecordParameterAnnotations_ApplyToProperties()
    {
        var result = TestCompilation.Walk(Usings + """
            public record Create([Required, StringLength(50, MinimumLength = 2)] string? Name, [Range(1, 9)] int Count);

            [Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpPost] public IActionResult Post(Create body) => Ok();
            }
            """);

        var schema = result.SharedSchemas["Create"];
        Assert.Contains("name", schema.RequiredProperties!);
        Assert.Equal(50, schema.Properties!["name"].Constraints!.MaxLength);
        Assert.Equal(2, schema.Properties!["name"].Constraints!.MinLength);
        Assert.Equal(9, schema.Properties!["count"].Constraints!.Maximum);
    }
}
