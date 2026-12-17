using JsonEditor.Core;
using Xunit;

namespace JsonEditor.Core.Tests;

public class SchemaValidatorTests
{
    private static JsonFileDocument Doc(string json) => JsonFileDocument.FromText(json);

    private static List<string> Validate(string schema, string json)
    {
        var validator = SchemaValidator.TryParse(schema, out var error);
        Assert.Null(error);
        Assert.NotNull(validator);
        return validator!.ValidateAll(Doc(json).Root);
    }

    [Fact]
    public void InvalidSchemaJsonIsRejected()
    {
        var validator = SchemaValidator.TryParse("{ not json", out var error);
        Assert.Null(validator);
        Assert.NotNull(error);
    }

    [Fact]
    public void NonObjectSchemaRootIsRejected()
    {
        var validator = SchemaValidator.TryParse("[1,2]", out var error);
        Assert.Null(validator);
        Assert.Contains("object", error);
    }

    [Fact]
    public void ValidDocumentPasses()
    {
        var schema = """
        {
          "type": "object",
          "required": ["name", "age"],
          "properties": {
            "name": { "type": "string", "minLength": 1 },
            "age": { "type": "integer", "minimum": 0 }
          }
        }
        """;
        Assert.Empty(Validate(schema, @"{ ""name"": ""Ada"", ""age"": 36 }"));
    }

    [Theory]
    [InlineData(@"{ ""a"": ""s"" }", "number", "string")]
    [InlineData(@"{ ""a"": 1 }", "string", "number")]
    [InlineData(@"{ ""a"": true }", "null", "boolean")]
    [InlineData(@"{ ""a"": [1] }", "object", "array")]
    public void TypeMismatchIsReported(string json, string expected, string got)
    {
        var schema = $@"{{ ""properties"": {{ ""a"": {{ ""type"": ""{expected}"" }} }} }}";
        var errors = Validate(schema, json);
        Assert.Single(errors);
        Assert.Contains($"expected {expected}", errors[0]);
        Assert.Contains($"got {got}", errors[0]);
        Assert.Contains("/a", errors[0]);
    }

    [Fact]
    public void IntegerTypeRejectsFraction()
    {
        var schema = @"{ ""properties"": { ""a"": { ""type"": ""integer"" } } }";
        Assert.Empty(Validate(schema, @"{ ""a"": 42 }"));
        Assert.Empty(Validate(schema, @"{ ""a"": 4.0 }"));   // 4.0 is integral
        Assert.Single(Validate(schema, @"{ ""a"": 4.5 }"));  // not integral
    }

    [Fact]
    public void TypeUnionArray()
    {
        var schema = @"{ ""properties"": { ""a"": { ""type"": [""string"", ""null""] } } }";
        Assert.Empty(Validate(schema, @"{ ""a"": ""s"" }"));
        Assert.Empty(Validate(schema, @"{ ""a"": null }"));
        Assert.Single(Validate(schema, @"{ ""a"": 1 }"));
    }

    [Fact]
    public void MissingRequiredProperty()
    {
        var schema = @"{ ""required"": [""id"", ""name""] }";
        var errors = Validate(schema, @"{ ""name"": ""x"" }");
        Assert.Single(errors);
        Assert.Contains("missing required property \"id\"", errors[0]);
        Assert.Contains("at root", errors[0]);
    }

    [Fact]
    public void AdditionalPropertiesFalse()
    {
        var schema = @"{ ""properties"": { ""a"": {} }, ""additionalProperties"": false }";
        Assert.Empty(Validate(schema, @"{ ""a"": 1 }"));
        var errors = Validate(schema, @"{ ""a"": 1, ""b"": 2 }");
        Assert.Single(errors);
        Assert.Contains("/b", errors[0]);
        Assert.Contains("unexpected property", errors[0]);
    }

    [Fact]
    public void AdditionalPropertiesSchema()
    {
        var schema = @"{ ""properties"": { ""a"": {} }, ""additionalProperties"": { ""type"": ""string"" } }";
        Assert.Empty(Validate(schema, @"{ ""a"": 1, ""b"": ""ok"" }"));
        Assert.Single(Validate(schema, @"{ ""a"": 1, ""b"": 42 }"));
    }

    [Fact]
    public void ItemsSchemaAppliesToEveryElement()
    {
        var schema = @"{ ""items"": { ""type"": ""number"" } }";
        Assert.Empty(Validate(schema, @"[1, 2, 3]"));
        var errors = Validate(schema, @"[1, ""two"", 3]");
        Assert.Single(errors);
        Assert.Contains("[1]", errors[0]); // the bad element is at index 1
    }

    [Fact]
    public void TupleItemsValidatePositionally()
    {
        var schema = @"{ ""items"": [ { ""type"": ""string"" }, { ""type"": ""number"" } ] }";
        Assert.Empty(Validate(schema, @"[""a"", 1]"));
        Assert.Single(Validate(schema, @"[""a"", ""b""]"));
    }

    [Fact]
    public void MinMaxItems()
    {
        var schema = @"{ ""minItems"": 2, ""maxItems"": 3 }";
        Assert.Single(Validate(schema, @"[1]"));            // too few
        Assert.Empty(Validate(schema, @"[1, 2]"));
        Assert.Empty(Validate(schema, @"[1, 2, 3]"));
        Assert.Single(Validate(schema, @"[1, 2, 3, 4]"));  // too many
    }

    [Fact]
    public void UniqueItems()
    {
        var schema = @"{ ""uniqueItems"": true }";
        Assert.Empty(Validate(schema, @"[1, 2, 3]"));
        Assert.Empty(Validate(schema, @"[""a"", ""b""]"));
        var errors = Validate(schema, @"[1, 2, 1]");
        Assert.Single(errors);
        Assert.Contains("duplicates", errors[0]);
    }

    [Fact]
    public void EnumAndConst()
    {
        var enumSchema = @"{ ""properties"": { ""a"": { ""enum"": [""red"", ""green""] } } }";
        Assert.Empty(Validate(enumSchema, @"{ ""a"": ""red"" }"));
        Assert.Single(Validate(enumSchema, @"{ ""a"": ""blue"" }"));

        const string constSchema = @"{ ""properties"": { ""a"": { ""const"": 42 } } }";
        Assert.Empty(Validate(constSchema, @"{ ""a"": 42 }"));
        Assert.Single(Validate(constSchema, @"{ ""a"": 43 }"));
    }

    [Fact]
    public void NumericBounds()
    {
        var schema = @"{ ""properties"": { ""a"": { ""minimum"": 0, ""maximum"": 10, ""exclusiveMaximum"": 10 } } }";
        Assert.Empty(Validate(schema, @"{ ""a"": 5 }"));
        Assert.Empty(Validate(schema, @"{ ""a"": 0 }"));
        Assert.Single(Validate(schema, @"{ ""a"": -1 }"));   // below minimum
        Assert.Single(Validate(schema, @"{ ""a"": 10 }"));   // exclusiveMaximum
    }

    [Fact]
    public void StringBoundsAndPattern()
    {
        var schema = @"{ ""properties"": { ""a"": { ""minLength"": 2, ""maxLength"": 4, ""pattern"": ""^[a-z]+$"" } } }";
        Assert.Empty(Validate(schema, @"{ ""a"": ""abc"" }"));
        Assert.Single(Validate(schema, @"{ ""a"": ""a"" }"));     // too short
        Assert.Single(Validate(schema, @"{ ""a"": ""abcde"" }")); // too long
        Assert.Single(Validate(schema, @"{ ""a"": ""AB1"" }"));   // pattern
    }

    [Fact]
    public void InvalidPatternInSchemaIsIgnored()
    {
        var schema = @"{ ""properties"": { ""a"": { ""pattern"": ""[unclosed"" } } }";
        Assert.Empty(Validate(schema, @"{ ""a"": ""anything"" }"));
    }

    [Fact]
    public void NestedPathsAreReported()
    {
        var schema = @"{ ""properties"": { ""user"": { ""properties"": { ""tags"": { ""items"": { ""type"": ""string"" } } } } } }";
        var errors = Validate(schema, @"{ ""user"": { ""tags"": [""ok"", 42] } }");
        Assert.Single(errors);
        Assert.Contains("/user/tags[1]", errors[0]);
    }

    [Fact]
    public void ErrorsAreCapped()
    {
        var schema = @"{ ""items"": { ""type"": ""number"" } }";
        var json = "[" + string.Join(",", Enumerable.Repeat("\"x\"", 200)) + "]";
        var errors = Validate(schema, json);
        Assert.True(errors.Count <= 50);
    }

    [Fact]
    public void UnknownKeywordsAreIgnored()
    {
        var schema = @"{ ""type"": ""object"", ""allOf"": [], ""$comment"": ""hi"", ""format"": ""email"" }";
        Assert.Empty(Validate(schema, @"{ ""a"": 1 }"));
    }

    [Fact]
    public void ValidateJoinsFirstErrors()
    {
        var schema = @"{ ""required"": [""a"", ""b"", ""c"", ""d"", ""e"", ""f""] }";
        var validator = SchemaValidator.TryParse(schema, out _)!;
        var text = validator.Validate(Doc("{}").Root);
        Assert.NotNull(text);
        Assert.Contains("missing required property", text);
        Assert.Contains("…and 1 more", text);
    }
}

public class SiblingSchemaTests : IDisposable
{
    private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
        "je-schema-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (System.IO.Directory.Exists(_dir))
            System.IO.Directory.Delete(_dir, true);
    }

    [Fact]
    public void FindSiblingSchemaPathFollowsConvention()
    {
        System.IO.Directory.CreateDirectory(_dir);
        var json = System.IO.Path.Combine(_dir, "data.json");
        System.IO.File.WriteAllText(json, "{}");
        Assert.Null(JsonFileDocument.FindSiblingSchemaPath(json));

        var schema = System.IO.Path.Combine(_dir, "data.schema.json");
        System.IO.File.WriteAllText(schema, "{}");
        Assert.Equal(schema, JsonFileDocument.FindSiblingSchemaPath(json));
    }

    [Fact]
    public void LoadPicksUpSiblingSchemaAndValidates()
    {
        System.IO.Directory.CreateDirectory(_dir);
        var json = System.IO.Path.Combine(_dir, "person.json");
        var schema = System.IO.Path.Combine(_dir, "person.schema.json");
        System.IO.File.WriteAllText(json, @"{ ""name"": ""Ada"", ""age"": ""thirty-six"" }");
        System.IO.File.WriteAllText(schema, """
        {
          "type": "object",
          "required": ["name"],
          "properties": {
            "name": { "type": "string" },
            "age": { "type": "integer" }
          }
        }
        """);

        var doc = JsonFileDocument.Load(json);
        Assert.NotNull(doc.Schema);
        Assert.Equal(schema, doc.SchemaFilePath);

        var errors = doc.ValidateSchema();
        Assert.Single(errors);
        Assert.Contains("/age", errors[0]);
        Assert.Contains("expected integer", errors[0]);
    }

    [Fact]
    public void InvalidSchemaFileSurfacesAsSchemaError()
    {
        System.IO.Directory.CreateDirectory(_dir);
        var json = System.IO.Path.Combine(_dir, "x.json");
        var schema = System.IO.Path.Combine(_dir, "x.schema.json");
        System.IO.File.WriteAllText(json, "{}");
        System.IO.File.WriteAllText(schema, "{ broken");

        var doc = JsonFileDocument.Load(json);
        Assert.Null(doc.Schema);
        Assert.NotNull(doc.SchemaError);
        Assert.Empty(doc.ValidateSchema()); // no validator → no schema errors
    }

    [Fact]
    public void NoSiblingSchemaMeansNoSchema()
    {
        System.IO.Directory.CreateDirectory(_dir);
        var json = System.IO.Path.Combine(_dir, "plain.json");
        System.IO.File.WriteAllText(json, "{}");

        var doc = JsonFileDocument.Load(json);
        Assert.Null(doc.Schema);
        Assert.Null(doc.SchemaFilePath);
        Assert.Empty(doc.ValidateSchema());
    }
}

public class LargeFileTests
{
    [Fact]
    public void WideArrayParsesAndRoundTrips()
    {
        // ~50k-element array: exercises the load/serialize path at scale.
        var items = Enumerable.Range(0, 50_000).Select(i => i.ToString()).ToArray();
        var text = "[" + string.Join(",", items) + "]";

        var doc = JsonFileDocument.FromText(text);
        Assert.True(doc.IsParsable);
        Assert.Equal(50_000, ((JsonEditNode)doc.Root).Children.Count);

        var serialized = doc.Serialize(0);
        Assert.Equal(text, serialized); // numbers keep raw text → byte-identical
    }

    [Fact]
    public void DeepNestingIsGuarded()
    {
        // 500 levels parse fine (within the depth limit).
        var ok = JsonFileDocument.FromText(Nest(500));
        Assert.True(ok.IsParsable);

        // 2000 levels exceed the parser's depth limit: rejected gracefully,
        // no stack overflow.
        var deep = JsonFileDocument.FromText(Nest(2000));
        Assert.False(deep.IsParsable);
        Assert.NotNull(deep.ParseError);
    }

    private static string Nest(int depth) =>
        string.Concat(Enumerable.Repeat("[", depth)) +
        string.Concat(Enumerable.Repeat("]", depth));

    [Fact]
    public void EditOnLargeDocStaysFastAndConsistent()
    {
        var items = Enumerable.Range(0, 20_000).Select(i => $"\"item{i}\"").ToArray();
        var doc = JsonFileDocument.FromText("[" + string.Join(",", items) + "]");
        var root = (JsonEditNode)doc.Root;

        doc.SetValueText(root.Children[12_345], "changed");
        Assert.Equal("changed", ((JsonEditNode)root.Children[12_345]).StringValue);
        Assert.Contains("\"changed\"", doc.CurrentText);

        doc.Undo();
        Assert.Equal("item12345", ((JsonEditNode)root.Children[12_345]).StringValue);
    }
}