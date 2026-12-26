using AsTronaut.Analyzer.Tests.Support;

namespace AsTronaut.Analyzer.Tests;

// [FromQuery] on a complex object flattens into one query parameter per property;
// free-form JSON containers map to an unconstrained object.
public class QueryBindingTests
{
    [Fact]
    public void FromQueryComplexObject_FlattensToPerPropertyParams()
    {
        var result = TestCompilation.Walk("""
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;

            [ApiController]
            [Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet]
                public IActionResult List([FromQuery] Filter filter) => Ok();
            }

            public class Filter
            {
                public int Page { get; set; }
                public string? Search { get; set; }
                public required string Sort { get; set; }
            }
            """);

        var route = result.Route("GET", "/items");
        var names = route.QueryParams!.Select(q => q.Name).ToList();

        Assert.Contains("Page", names);
        Assert.Contains("Search", names);
        Assert.Contains("Sort", names);
        // The container object itself is not a single query parameter.
        Assert.DoesNotContain("filter", names);

        var page = route.QueryParams!.Single(q => q.Name == "Page");
        Assert.Equal("integer", page.Schema.PrimitiveType);
        Assert.True(route.QueryParams!.Single(q => q.Name == "Sort").Required);
    }

    [Fact]
    public void FromQueryScalar_StaysASingleParam()
    {
        var result = TestCompilation.Walk("""
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;

            [ApiController]
            [Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet]
                public IActionResult List([FromQuery] int page) => Ok();
            }
            """);

        var route = result.Route("GET", "/items");
        var q = Assert.Single(route.QueryParams!);
        Assert.Equal("page", q.Name);
    }

    [Fact]
    public void JsonElement_IsFreeFormObject()
    {
        var result = TestCompilation.Walk("""
            using System.Text.Json;
            using Microsoft.AspNetCore.Mvc;
            namespace Demo;

            [ApiController]
            [Route("x")]
            public class XController : ControllerBase
            {
                [HttpPost]
                public IActionResult Post([FromBody] Payload p) => Ok();
            }

            public class Payload { public JsonElement Data { get; set; } }
            """);

        var data = result.SharedSchemas["Payload"].Properties!["data"];
        Assert.Equal(AsTronaut.Analyzer.Ir.Schema.Types.Kind.Object, data.Kind);
        Assert.Empty(data.Properties); // no leaked internal members
    }
}
