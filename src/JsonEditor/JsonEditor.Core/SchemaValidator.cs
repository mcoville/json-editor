using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JsonEditor.Core;

/// <summary>
/// Minimal JSON Schema validator (a pragmatic subset of draft-07), operating
/// directly on the editable node tree.
/// <para>
/// Supported keywords: <c>type</c>, <c>enum</c>, <c>const</c>, <c>required</c>,
/// <c>properties</c>, <c>additionalProperties</c>, <c>minProperties</c>,
/// <c>maxProperties</c>, <c>items</c> (schema or tuple array), <c>minItems</c>,
/// <c>maxItems</c>, <c>uniqueItems</c>, <c>minimum</c>, <c>maximum</c>,
/// <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c>, <c>minLength</c>,
/// <c>maxLength</c>, <c>pattern</c>.
/// </para>
/// <para>
/// Not supported: <c>$ref</c>/<c>$id</c> resolution, <c>allOf</c>/<c>anyOf</c>/
/// <c>oneOf</c>/<c>not</c>, format, and numeric multiples. Unknown keywords are
/// ignored. Object comparison (for <c>enum</c>/<c>const</c>) is order-sensitive.
/// </para>
/// </summary>
public sealed class SchemaValidator
{
    private const int MaxErrors = 50;
    private const int UniqueItemsLimit = 500; // skip O(n²) uniqueness check beyond this

    private readonly JsonElement _schema;

    private SchemaValidator(JsonElement schema) => _schema = schema;

    /// <summary>
    /// Parses schema text. Returns null (with <paramref name="error"/> set) when the
    /// text is not valid JSON or the schema root is not an object.
    /// </summary>
    public static SchemaValidator? TryParse(string schemaJson, out string? error)
    {
        try
        {
            using var doc = JsonDocument.Parse(schemaJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "schema root must be a JSON object";
                return null;
            }
            error = null;
            return new SchemaValidator(doc.RootElement.Clone());
        }
        catch (JsonException ex)
        {
            error = ex.LineNumber > 0 ? $"{ex.Message} (line {ex.LineNumber})" : ex.Message;
            return null;
        }
    }

    /// <summary>Validates the tree; returns every error found (capped). Empty list = valid.</summary>
    public List<string> ValidateAll(JsonEditNode root)
    {
        var errors = new List<string>();
        ValidateNode(root, "", _schema, errors);
        return errors;
    }

    /// <summary>Convenience: the first few errors joined, or null when valid.</summary>
    public string? Validate(JsonEditNode root)
    {
        var errors = ValidateAll(root);
        if (errors.Count == 0) return null;
        var shown = errors.Take(5);
        var text = string.Join("\n", shown);
        return errors.Count > 5 ? text + $"\n…and {errors.Count - 5} more" : text;
    }

    // ---- Node validation ----

    private void ValidateNode(JsonEditNode node, string path, JsonElement schema, List<string> errors)
    {
        if (errors.Count >= MaxErrors) return;
        if (schema.ValueKind != JsonValueKind.Object) return; // non-object subschemas (e.g. true) accept anything

        if (TryProp(schema, "type", out var typeEl) && !MatchesType(node, typeEl))
            AddError(errors, path, $"expected {DescribeType(typeEl)}, got {JsonTypeName(node.Kind)}");

        if (TryProp(schema, "const", out var constEl) && !JsonEquals(node, constEl))
            AddError(errors, path, "value does not match \"const\"");

        if (TryProp(schema, "enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var any = false;
            foreach (var candidate in enumEl.EnumerateArray())
                if (JsonEquals(node, candidate)) { any = true; break; }
            if (!any)
                AddError(errors, path, "value is not one of the allowed enum values");
        }

        switch (node.Kind)
        {
            case JsonNodeKind.Object:
                ValidateObject(node, path, schema, errors);
                break;
            case JsonNodeKind.Array:
                ValidateArray(node, path, schema, errors);
                break;
            case JsonNodeKind.String:
                ValidateString(node, path, schema, errors);
                break;
            case JsonNodeKind.Number:
                ValidateNumber(node, path, schema, errors);
                break;
        }
    }

    private void ValidateObject(JsonEditNode node, string path, JsonElement schema, List<string> errors)
    {
        if (TryProp(schema, "required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in reqEl.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.String) continue;
                var name = r.GetString()!;
                if (!node.Children.Any(c => c.Key == name))
                    AddError(errors, path, $"missing required property \"{name}\"");
            }
        }

        if (TryProp(schema, "minProperties", out var minEl) && minEl.TryGetDouble(out var min) &&
            node.Children.Count < min)
            AddError(errors, path, $"expected at least {min} properties, got {node.Children.Count}");

        if (TryProp(schema, "maxProperties", out var maxEl) && maxEl.TryGetDouble(out var max) &&
            node.Children.Count > max)
            AddError(errors, path, $"expected at most {max} properties, got {node.Children.Count}");

        var hasProps = TryProp(schema, "properties", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object;
        var hasAddProps = TryProp(schema, "additionalProperties", out var addPropsEl);

        foreach (var child in node.Children)
        {
            var childPath = path + "/" + child.Key;
            if (hasProps && TryProp(propsEl, child.Key, out var sub))
                ValidateNode(child, childPath, sub, errors);
            else if (hasAddProps)
            {
                if (addPropsEl.ValueKind == JsonValueKind.False)
                    AddError(errors, childPath, $"unexpected property \"{child.Key}\" (additionalProperties is false)");
                else if (addPropsEl.ValueKind == JsonValueKind.Object)
                    ValidateNode(child, childPath, addPropsEl, errors);
            }
            if (errors.Count >= MaxErrors) return;
        }
    }

    private void ValidateArray(JsonEditNode node, string path, JsonElement schema, List<string> errors)
    {
        if (TryProp(schema, "items", out var itemsEl))
        {
            if (itemsEl.ValueKind == JsonValueKind.Object)
            {
                for (var i = 0; i < node.Children.Count; i++)
                {
                    ValidateNode(node.Children[i], $"{path}[{i}]", itemsEl, errors);
                    if (errors.Count >= MaxErrors) return;
                }
            }
            else if (itemsEl.ValueKind == JsonValueKind.Array) // tuple validation
            {
                var tuple = itemsEl.EnumerateArray().ToList();
                var count = Math.Min(node.Children.Count, tuple.Count);
                for (var i = 0; i < count; i++)
                {
                    ValidateNode(node.Children[i], $"{path}[{i}]", tuple[i], errors);
                    if (errors.Count >= MaxErrors) return;
                }
            }
        }

        if (TryProp(schema, "minItems", out var minEl) && minEl.TryGetDouble(out var min) &&
            node.Children.Count < min)
            AddError(errors, path, $"expected at least {min} items, got {node.Children.Count}");

        if (TryProp(schema, "maxItems", out var maxEl) && maxEl.TryGetDouble(out var max) &&
            node.Children.Count > max)
            AddError(errors, path, $"expected at most {max} items, got {node.Children.Count}");

        if (TryProp(schema, "uniqueItems", out var uniqEl) && uniqEl.ValueKind == JsonValueKind.True &&
            node.Children.Count <= UniqueItemsLimit)
        {
            var elements = node.Children.Select(ToElement).ToList();
            for (var i = 1; i < node.Children.Count; i++)
            {
                for (var j = 0; j < i; j++)
                {
                    if (!JsonEquals(node.Children[i], elements[j]))
                        continue;
                    AddError(errors, path, $"items [{i}] and [{j}] are duplicates (uniqueItems)");
                    i = node.Children.Count; // report once, then stop
                    break;
                }
                if (errors.Count >= MaxErrors) return;
            }
        }
    }

    private void ValidateString(JsonEditNode node, string path, JsonElement schema, List<string> errors)
    {
        if (TryProp(schema, "minLength", out var minEl) && minEl.TryGetDouble(out var min) &&
            node.StringValue.Length < min)
            AddError(errors, path, $"string is shorter than {min} characters");

        if (TryProp(schema, "maxLength", out var maxEl) && maxEl.TryGetDouble(out var max) &&
            node.StringValue.Length > max)
            AddError(errors, path, $"string is longer than {max} characters");

        if (TryProp(schema, "pattern", out var patEl) && patEl.ValueKind == JsonValueKind.String)
        {
            try
            {
                if (!Regex.IsMatch(node.StringValue, patEl.GetString()!))
                    AddError(errors, path, $"string does not match pattern {patEl.GetString()}");
            }
            catch (ArgumentException)
            {
                // Invalid regex in the schema: ignore rather than fail every string.
            }
        }
    }

    private void ValidateNumber(JsonEditNode node, string path, JsonElement schema, List<string> errors)
    {
        if (!double.TryParse(node.NumberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return; // malformed numbers are the tree validator's job

        if (TryProp(schema, "minimum", out var minEl) && minEl.TryGetDouble(out var min) && value < min)
            AddError(errors, path, $"value {node.NumberText} is less than minimum {min}");

        if (TryProp(schema, "maximum", out var maxEl) && maxEl.TryGetDouble(out var max) && value > max)
            AddError(errors, path, $"value {node.NumberText} is greater than maximum {max}");

        if (TryProp(schema, "exclusiveMinimum", out var exMinEl) && exMinEl.TryGetDouble(out var exMin) && value <= exMin)
            AddError(errors, path, $"value {node.NumberText} is not greater than exclusive minimum {exMin}");

        if (TryProp(schema, "exclusiveMaximum", out var exMaxEl) && exMaxEl.TryGetDouble(out var exMax) && value >= exMax)
            AddError(errors, path, $"value {node.NumberText} is not less than exclusive maximum {exMax}");
    }

    // ---- Type handling ----

    private static bool MatchesType(JsonEditNode node, JsonElement typeEl)
    {
        if (typeEl.ValueKind == JsonValueKind.String)
            return MatchesSingleType(node, typeEl.GetString());

        if (typeEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in typeEl.EnumerateArray())
                if (t.ValueKind == JsonValueKind.String && MatchesSingleType(node, t.GetString()))
                    return true;
            return false;
        }
        return true; // unrecognized shape: don't guess
    }

    private static bool MatchesSingleType(JsonEditNode node, string? type) => type switch
    {
        "object" => node.Kind == JsonNodeKind.Object,
        "array" => node.Kind == JsonNodeKind.Array,
        "string" => node.Kind == JsonNodeKind.String,
        "boolean" => node.Kind == JsonNodeKind.Boolean,
        "null" => node.Kind == JsonNodeKind.Null,
        "number" => node.Kind == JsonNodeKind.Number,
        "integer" => node.Kind == JsonNodeKind.Number && IsIntegral(node.NumberText),
        _ => true, // unknown type name: don't guess
    };

    private static bool IsIntegral(string numberText) =>
        double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) &&
        !double.IsInfinity(d) && d == Math.Truncate(d);

    private static string DescribeType(JsonElement typeEl)
    {
        if (typeEl.ValueKind == JsonValueKind.String) return typeEl.GetString() ?? "?";
        if (typeEl.ValueKind == JsonValueKind.Array)
        {
            var names = typeEl.EnumerateArray()
                .Where(t => t.ValueKind == JsonValueKind.String)
                .Select(t => t.GetString());
            return string.Join(" or ", names);
        }
        return "?";
    }

    private static string JsonTypeName(JsonNodeKind kind) => kind switch
    {
        JsonNodeKind.Object => "object",
        JsonNodeKind.Array => "array",
        JsonNodeKind.String => "string",
        JsonNodeKind.Number => "number",
        JsonNodeKind.Boolean => "boolean",
        _ => "null",
    };

    // ---- Value equality (enum / const / uniqueItems) ----

    /// <summary>Structural JSON equality between a tree node and a schema element.</summary>
    private static bool JsonEquals(JsonEditNode node, JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
                return node.Kind == JsonNodeKind.Null;
            case JsonValueKind.True:
                return node.Kind == JsonNodeKind.Boolean && node.BoolValue;
            case JsonValueKind.False:
                return node.Kind == JsonNodeKind.Boolean && !node.BoolValue;
            case JsonValueKind.String:
                return node.Kind == JsonNodeKind.String && node.StringValue == el.GetString();
            case JsonValueKind.Number:
                return node.Kind == JsonNodeKind.Number &&
                       double.TryParse(node.NumberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
                       a == el.GetDouble();
            case JsonValueKind.Object:
            {
                if (node.Kind != JsonNodeKind.Object) return false;
                var props = el.EnumerateObject().ToList();
                if (props.Count != node.Children.Count) return false;
                for (var i = 0; i < props.Count; i++)
                    if (props[i].Name != node.Children[i].Key || !JsonEquals(node.Children[i], props[i].Value))
                        return false;
                return true;
            }
            case JsonValueKind.Array:
            {
                if (node.Kind != JsonNodeKind.Array) return false;
                var items = el.EnumerateArray().ToList();
                if (items.Count != node.Children.Count) return false;
                for (var i = 0; i < items.Count; i++)
                    if (!JsonEquals(node.Children[i], items[i]))
                        return false;
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>Minimal element form of a node, used only for uniqueItems pairwise comparison.</summary>
    private static JsonElement ToElement(JsonEditNode node)
    {
        var text = node.Kind switch
        {
            JsonNodeKind.Object or JsonNodeKind.Array => CompactSerialize(node),
            JsonNodeKind.String => JsonSerializer.Serialize(node.StringValue),
            JsonNodeKind.Number => node.NumberText,
            JsonNodeKind.Boolean => node.BoolText,
            _ => "null",
        };
        return JsonDocument.Parse(text).RootElement; // intentionally not disposed: pooled, tiny, short-lived
    }

    private static string CompactSerialize(JsonEditNode node)
    {
        var sb = new System.Text.StringBuilder();
        WriteCompact(node, sb);
        return sb.ToString();
    }

    private static void WriteCompact(JsonEditNode node, System.Text.StringBuilder sb)
    {
        switch (node.Kind)
        {
            case JsonNodeKind.Object:
                sb.Append('{');
                for (var i = 0; i < node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    sb.Append(JsonSerializer.Serialize(child.Key));
                    sb.Append(':');
                    WriteCompact(child, sb);
                    if (i < node.Children.Count - 1) sb.Append(',');
                }
                sb.Append('}');
                break;
            case JsonNodeKind.Array:
                sb.Append('[');
                for (var i = 0; i < node.Children.Count; i++)
                {
                    WriteCompact(node.Children[i], sb);
                    if (i < node.Children.Count - 1) sb.Append(',');
                }
                sb.Append(']');
                break;
            case JsonNodeKind.String:
                sb.Append(JsonSerializer.Serialize(node.StringValue));
                break;
            case JsonNodeKind.Number:
                sb.Append(node.NumberText);
                break;
            case JsonNodeKind.Boolean:
                sb.Append(node.BoolText);
                break;
            default:
                sb.Append("null");
                break;
        }
    }

    // ---- Helpers ----

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value))
            return true;
        value = default;
        return false;
    }

    private static void AddError(List<string> errors, string path, string message)
    {
        if (errors.Count >= MaxErrors) return;
        errors.Add($"at {(path.Length == 0 ? "root" : path)}: {message}");
    }
}