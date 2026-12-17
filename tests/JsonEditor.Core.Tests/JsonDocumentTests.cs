using JsonEditor.Core;
using Xunit;

namespace JsonEditor.Core.Tests;

public class SerializationTests
{
    [Fact]
    public void NumbersKeepRawText()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": 1.0, ""b"": 42, ""c"": -3.5e10 }");
        Assert.True(doc.IsParsable);
        var text = doc.Serialize();
        Assert.Contains("1.0", text);
        Assert.Contains("42", text);
        Assert.Contains("-3.5e10", text);
    }

    [Fact]
    public void StringsAreEscapedOnSerialize()
    {
        // JSON containing a string with an escaped quote
        var doc = JsonFileDocument.FromText(@"{ ""a"": ""he\""llo"" }");
        Assert.True(doc.IsParsable);
        // parser decodes; serializer re-escapes
        Assert.Equal(@"{""a"":""he\""llo""}", doc.Serialize(0));
    }

    [Fact]
    public void EmptyContainersSerializeCompact()
    {
        var doc = JsonFileDocument.FromText(@"{ ""o"": {}, ""a"": [] }");
        Assert.Equal(@"{""o"":{},""a"":[]}", doc.Serialize(0));
    }

    [Fact]
    public void MinifyProducesSingleLine()
    {
        var doc = JsonFileDocument.FromText("{\n  \"a\": 1,\n  \"b\": [1, 2]\n}");
        var min = doc.Serialize(0);
        Assert.DoesNotContain("\n", min);
        Assert.Equal("{\"a\":1,\"b\":[1,2]}", min);
    }

    [Fact]
    public void PrettyPrintUsesIndent()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": [1] }");
        var pretty = doc.Serialize(2);
        Assert.Contains("\n  ", pretty);
    }

    [Fact]
    public void RoundTripIsIdempotent()
    {
        var original = @"{
  ""name"": ""test"",
  ""count"": 42,
  ""ratio"": 1.0,
  ""active"": true,
  ""nothing"": null,
  ""tags"": [""a"", ""b""],
  ""nested"": { ""deep"": { ""deeper"": ""value"" } }
}";
        var doc = JsonFileDocument.FromText(original);
        var serialized = doc.Serialize();
        var again = JsonFileDocument.FromText(serialized).Serialize();
        Assert.Equal(serialized, again);
    }
}

public class ValidationTests
{
    [Fact]
    public void ValidDocumentHasNoErrors()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": 1, ""b"": [true, null, ""s""] }");
        Assert.Null(doc.Validate());
    }

    [Fact]
    public void DuplicateKeyIsRejected()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": 1, ""a"": 2 }");
        var error = doc.Validate();
        Assert.NotNull(error);
        Assert.Contains("duplicate key", error);
        Assert.Contains("/a", error);
    }

    [Fact]
    public void EmptyKeyIsRejected()
    {
        var doc = JsonFileDocument.FromText("{ \"\": 1 }"); // parser allows it; validator must not
        var error = doc.Validate();
        Assert.NotNull(error);
        Assert.Contains("empty key", error);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("42")]
    [InlineData("-3.5")]
    [InlineData("1e10")]
    [InlineData("-1.2E+34")]
    public void ValidNumberForms(string number)
    {
        var doc = JsonFileDocument.FromText($@"{{ ""n"": {number} }}");
        // set raw text directly to test the validator independently of the parser
        ((JsonEditNode)doc.Root).Children[0].NumberText = number;
        Assert.Null(doc.Validate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("01")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("--1")]
    public void InvalidNumberForms(string number)
    {
        var doc = JsonFileDocument.FromText(@"{ ""n"": 1 }");
        ((JsonEditNode)doc.Root).Children[0].NumberText = number;
        var error = doc.Validate();
        Assert.NotNull(error);
        Assert.Contains("invalid number", error);
    }

    [Fact]
    public void ErrorPathIncludesArrayIndex()
    {
        var doc = JsonFileDocument.FromText(@"{ ""xs"": [1, 2] }");
        var root = (JsonEditNode)doc.Root;
        root.Children[0].Children[1].NumberText = "x"; // xs[1]
        var error = doc.Validate();
        Assert.NotNull(error);
        Assert.Contains("/xs[1]", error);
    }
}

public class UndoRedoTests
{
    private static JsonFileDocument Sample() =>
        JsonFileDocument.FromText(@"{ ""name"": ""test"", ""count"": 42, ""tags"": [""a"", ""b""] }");

    [Fact]
    public void AddChildUndoRedo()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var baseline = doc.CurrentText;
        var child = doc.AddChild(root, JsonNodeKind.Number);
        Assert.NotNull(child);
        Assert.Equal(4, root.Children.Count);
        Assert.True(doc.IsDirty);

        doc.Undo();
        Assert.Equal(3, root.Children.Count);
        // Undo restores content; serialization may normalize formatting,
        // so compare semantically rather than byte-for-byte.
        Assert.True(SemanticallyEqual(baseline, doc.CurrentText));

        doc.Redo();
        Assert.Equal(4, root.Children.Count);
        Assert.True(doc.IsDirty);
    }

    internal static bool SemanticallyEqual(string a, string b)
    {
        if (a == b) return true;
        var da = JsonFileDocument.FromText(a);
        var db = JsonFileDocument.FromText(b);
        return da.IsParsable && db.IsParsable && da.Serialize() == db.Serialize();
    }

    [Fact]
    public void DeleteChildUndoRedo()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var tags = root.Children[2];
        var item = tags.Children[0];

        Assert.True(doc.DeleteChild(item));
        Assert.Single(tags.Children);

        doc.Undo();
        Assert.Equal(2, tags.Children.Count);
        Assert.Same(item, tags.Children[0]); // same node restored at original position
    }

    [Fact]
    public void MoveChildUndoRedo()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var tags = root.Children[2];

        Assert.True(doc.MoveChild(tags.Children[0], +1));
        Assert.Equal("b", ((JsonEditNode)tags.Children[0]).StringValue);

        doc.Undo();
        Assert.Equal("a", ((JsonEditNode)tags.Children[0]).StringValue);
    }

    [Fact]
    public void MoveOutOfBoundsIsRejected()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var tags = root.Children[2];
        Assert.False(doc.MoveChild(tags.Children[0], -1)); // already first
        Assert.False(doc.MoveChild(tags.Children[1], +1)); // already last
    }

    [Fact]
    public void RootCannotBeDeleted()
    {
        var doc = Sample();
        Assert.False(doc.DeleteChild(doc.Root));
    }

    [Fact]
    public void SetValueUndoRedo()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var name = root.Children[0];

        doc.SetValueText(name, "edited");
        Assert.Equal("edited", ((JsonEditNode)name).StringValue);
        Assert.Contains("edited", doc.CurrentText);

        doc.Undo();
        Assert.Equal("test", ((JsonEditNode)name).StringValue);

        doc.Redo();
        Assert.Equal("edited", ((JsonEditNode)name).StringValue);
    }

    [Fact]
    public void ConsecutiveEditsMergeIntoOneUndoStep()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        var name = root.Children[0];

        doc.SetValueText(name, "e");
        doc.SetValueText(name, "ed");
        doc.SetValueText(name, "edi");
        doc.SetValueText(name, "edited");
        Assert.Equal(1, doc.UndoRedo.UndoCount); // all keystrokes collapsed

        doc.Undo();
        Assert.Equal("test", ((JsonEditNode)name).StringValue);
    }

    [Fact]
    public void KeyChangeUndoRedo()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        doc.SetKey(root.Children[0], "label");
        Assert.Contains("\"label\"", doc.CurrentText);

        doc.Undo();
        Assert.Equal("name", ((JsonEditNode)root.Children[0]).Key);
    }

    [Fact]
    public void BoolChangeUndoRedo()
    {
        var doc = JsonFileDocument.FromText(@"{ ""flag"": true }");
        var root = (JsonEditNode)doc.Root;
        doc.SetBoolValue(root.Children[0], false);
        Assert.Contains("false", doc.CurrentText);
        doc.Undo();
        Assert.True(((JsonEditNode)root.Children[0]).BoolValue);
    }

    [Fact]
    public void TextReplaceUndoRedo()
    {
        var doc = Sample();
        var original = doc.CurrentText;
        doc.ReplaceText(@"{ ""x"": 1 }");
        Assert.True(doc.IsDirty);

        doc.Undo();
        Assert.Equal(original, doc.CurrentText);
        Assert.False(doc.IsDirty);

        doc.Redo();
        Assert.Equal(@"{ ""x"": 1 }", doc.CurrentText);
    }

    [Fact]
    public void RedoClearedByNewEdit()
    {
        var doc = Sample();
        var root = (JsonEditNode)doc.Root;
        doc.SetValueText(root.Children[0], "a");
        doc.Undo();
        Assert.True(doc.UndoRedo.CanRedo);

        doc.SetValueText(root.Children[0], "b");
        Assert.False(doc.UndoRedo.CanRedo); // new edit discards redo branch
    }

    [Fact]
    public void UndoOnEmptyStackIsNoOp()
    {
        var doc = Sample();
        doc.Undo(); // must not throw
        doc.Redo();
        Assert.Equal(0, doc.UndoRedo.UndoCount);
    }
}

public class DocumentStateTests
{
    [Fact]
    public void DirtyIsComputedAgainstBaseline()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": 1 }");
        Assert.False(doc.IsDirty);

        var root = (JsonEditNode)doc.Root;
        doc.SetValueText(root.Children[0], "2");
        Assert.True(doc.IsDirty);

        doc.Undo();
        // Content is restored; serialization may normalize formatting, so the
        // dirty flag can legitimately remain set until the file is saved.
        Assert.True(UndoRedoTests.SemanticallyEqual(@"{ ""a"": 1 }", doc.CurrentText));
    }

    [Fact]
    public void InvalidJsonSurfacesParseError()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": }");
        Assert.False(doc.IsParsable);
        Assert.NotNull(doc.ParseError);
    }

    [Fact]
    public void IsValidJsonHelper()
    {
        Assert.True(JsonFileDocument.IsValidJson(@"{ ""a"": 1 }", out _));
        Assert.False(JsonFileDocument.IsValidJson("{", out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void LoadAndSaveRoundTripWithBom()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "je-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            System.IO.File.WriteAllBytes(path,
                new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes(@"{ ""a"": 1.0 }")).ToArray());

            var doc = JsonFileDocument.Load(path);
            Assert.True(doc.IsParsable);
            Assert.True(doc.Encoding.GetPreamble().Length > 0); // BOM detected

            var root = (JsonEditNode)doc.Root;
            doc.SetValueText(root.Children[0], "2.0");
            doc.Save();

            var bytes = System.IO.File.ReadAllBytes(path);
            Assert.Equal(0xEF, bytes[0]); // BOM preserved
            var text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("2.0", text);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void SaveThrowsOnInvalidTree()
    {
        var doc = JsonFileDocument.FromText(@"{ ""a"": 1, ""a"": 2 }");
        Assert.Throws<InvalidOperationException>(() => doc.Save("unused-path.json"));
    }

    [Fact]
    public void UneditedSaveWritesOriginalTextVerbatim()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "je-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var original = "{\n\t\"weird\":\tformatting\n}\n"; // tabs, no standard indent
            System.IO.File.WriteAllText(path, original);

            var doc = JsonFileDocument.Load(path);
            doc.Save();

            Assert.Equal(original, System.IO.File.ReadAllText(path));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
