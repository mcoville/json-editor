using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JsonEditor.Core;

/// <summary>
/// An editable JSON document. Holds the node tree, the current text representation,
/// and the on-disk baseline text; dirty state is derived from comparing the two.
/// All mutations are recorded on an undo/redo stack.
/// </summary>
public sealed class JsonFileDocument
{
    private const int MaxDepth = 1000; // guard against pathological nesting blowing the stack

    // Parser depth limit, matched to MaxDepth so the tree guard is the real boundary.
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = MaxDepth,
    };

    private static readonly Regex JsonNumberRegex = new(
        @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$",
        RegexOptions.Compiled);

    /// <summary>
    /// Minimal JSON string escaping: standard short escapes (\" \\ \n …) and
    /// \uXXXX only for control characters. Non-ASCII passes through verbatim.
    /// </summary>
    private static string QuoteString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ')
                        sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    public string? FilePath { get; private set; }

    /// <summary>Encoding detected on load (BOM-aware); reused on save.</summary>
    public Encoding Encoding { get; private set; } = new UTF8Encoding(false);

    public JsonEditNode Root { get; private set; } = new(null, JsonNodeKind.Null);

    /// <summary>Current serialized text (source of truth for saving and the text view).</summary>
    public string CurrentText { get; private set; } = "";

    /// <summary>True when the document differs from the last loaded/saved content.</summary>
    public bool IsDirty => CurrentText != _originalText;

    public UndoRedoManager UndoRedo { get; } = new();

    /// <summary>Raised after any mutation (tree or text) so the UI can refresh.</summary>
    public event Action? Changed;

    public string DisplayName =>
        FilePath is null ? "Untitled" : System.IO.Path.GetFileName(FilePath);

    private string _originalText = "";

    // ---- Loading ----

    public static JsonFileDocument Load(string path)
    {
        var bytes = System.IO.File.ReadAllBytes(path);
        var (encoding, text) = DecodeText(bytes);
        var doc = FromText(text);
        doc.FilePath = path;
        doc.Encoding = encoding;
        doc.TryLoadSchema();
        return doc;
    }

    // ---- JSON Schema (sibling .schema.json convention) ----

    /// <summary>
    /// Sibling schema convention: <c>data.json</c> → <c>data.schema.json</c> in the same
    /// directory. Returns null when no such file exists.
    /// </summary>
    public static string? FindSiblingSchemaPath(string jsonPath)
    {
        var dir = System.IO.Path.GetDirectoryName(jsonPath);
        var name = System.IO.Path.GetFileNameWithoutExtension(jsonPath);
        if (string.IsNullOrEmpty(dir) || name.Length == 0) return null;
        var candidate = System.IO.Path.Combine(dir, name + ".schema.json");
        return System.IO.File.Exists(candidate) ? candidate : null;
    }

    /// <summary>Schema loaded from the sibling <c>.schema.json</c>, if any. Null when no schema applies.</summary>
    public SchemaValidator? Schema { get; private set; }

    /// <summary>Path of the sibling schema file that was found (may have failed to load).</summary>
    public string? SchemaFilePath { get; private set; }

    /// <summary>Error message when a sibling schema file exists but could not be loaded.</summary>
    public string? SchemaError { get; private set; }

    /// <summary>
    /// Looks for a sibling <c>.schema.json</c> and loads it. Best effort: problems surface
    /// via <see cref="SchemaError"/>, never by throwing. Called automatically by <see cref="Load"/>.
    /// </summary>
    public void TryLoadSchema()
    {
        Schema = null;
        SchemaError = null;
        SchemaFilePath = null;
        if (FilePath is null) return;

        var schemaPath = FindSiblingSchemaPath(FilePath);
        if (schemaPath is null) return;
        SchemaFilePath = schemaPath;

        try
        {
            var text = System.IO.File.ReadAllText(schemaPath);
            Schema = SchemaValidator.TryParse(text, out var err);
            SchemaError = err;
        }
        catch (Exception ex)
        {
            SchemaError = ex.Message;
        }
    }

    /// <summary>Schema validation errors for the current tree. Empty when no schema or when valid.</summary>
    public List<string> ValidateSchema() => Schema?.ValidateAll(Root) ?? [];

    /// <summary>Parses text into an editable document. Never throws; errors surface via <see cref="ParseError"/>.</summary>
    public static JsonFileDocument FromText(string text)
    {
        var doc = new JsonFileDocument();
        doc.CurrentText = text;
        doc._originalText = text;
        doc.ParseIntoRoot(text);
        return doc;
    }

    /// <summary>Parse error (with line number) when the opened text was not valid JSON.</summary>
    public string? ParseError { get; private set; }

    public bool IsParsable => ParseError is null;

    /// <summary>Standalone JSON validity check used by the text editor's live feedback.</summary>
    public static bool IsValidJson(string text, out string? error)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, ParseOptions);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.LineNumber > 0 ? $"{ex.Message} (line {ex.LineNumber})" : ex.Message;
            return false;
        }
    }

    private void ParseIntoRoot(string text)
    {
        try
        {
            using var jsonDoc = JsonDocument.Parse(text, ParseOptions);
            Root = Build(null, null, jsonDoc.RootElement, 0);
            ParseError = null;
        }
        catch (JsonException ex)
        {
            Root = new JsonEditNode(null, JsonNodeKind.Null);
            ParseError = ex.LineNumber > 0
                ? $"{ex.Message} (line {ex.LineNumber})"
                : ex.Message;
        }
    }

    private static (Encoding, string) DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(true), Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode, Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2)); // UTF-16 LE
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode, Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2)); // UTF-16 BE
        return (new UTF8Encoding(false), Encoding.UTF8.GetString(bytes));
    }

    private static JsonEditNode Build(JsonEditNode? parent, string? key, JsonElement el, int depth)
    {
        if (depth >= MaxDepth)
            return new JsonEditNode(parent, JsonNodeKind.Null) { Key = key ?? "" };

        var kind = el.ValueKind switch
        {
            JsonValueKind.Object => JsonNodeKind.Object,
            JsonValueKind.Array => JsonNodeKind.Array,
            JsonValueKind.String => JsonNodeKind.String,
            JsonValueKind.Number => JsonNodeKind.Number,
            JsonValueKind.True or JsonValueKind.False => JsonNodeKind.Boolean,
            _ => JsonNodeKind.Null,
        };

        var node = new JsonEditNode(parent, kind) { Key = key ?? "" };

        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                    node.Children.Add(Build(node, prop.Name, prop.Value, depth + 1));
                break;
            case JsonValueKind.Array:
                foreach (var child in el.EnumerateArray())
                    node.Children.Add(Build(node, null, child, depth + 1));
                break;
            case JsonValueKind.String:
                node.StringValue = el.GetString() ?? "";
                break;
            case JsonValueKind.Number:
                node.NumberText = el.GetRawText(); // keep raw for fidelity
                break;
            case JsonValueKind.True:
                node.BoolValue = true;
                break;
        }
        return node;
    }

    // ---- Tree mutations (each records an undo action) ----

    /// <summary>Regenerates <see cref="CurrentText"/> from the tree after a mutation.</summary>
    private void SyncTextFromTree() => CurrentText = Serialize();

    private void RaiseChanged() => Changed?.Invoke();

    public void Undo()
    {
        if (!UndoRedo.CanUndo) return;
        UndoRedo.Undo();
        RaiseChanged();
    }

    public void Redo()
    {
        if (!UndoRedo.CanRedo) return;
        UndoRedo.Redo();
        RaiseChanged();
    }

    /// <summary>Adds a child of the given kind. Returns the new node, or null if the parent can't hold children.</summary>
    public JsonEditNode? AddChild(JsonEditNode parent, JsonNodeKind kind)
    {
        if (!parent.IsContainer) return null;

        var child = new JsonEditNode(parent, kind);
        if (parent.Kind == JsonNodeKind.Object)
            child.Key = UniqueKey(parent);

        var index = parent.Children.Count;
        parent.Children.Add(child);
        RefreshSiblings(parent);
        SyncTextFromTree();
        UndoRedo.Push(new AddChildAction(this, parent, child, index));
        RaiseChanged();
        return child;
    }

    private static string UniqueKey(JsonEditNode parent)
    {
        var existing = parent.Children.Select(c => c.Key).ToHashSet();
        if (!existing.Contains("newKey")) return "newKey";
        var i = 2;
        while (existing.Contains($"newKey{i}")) i++;
        return $"newKey{i}";
    }

    public bool DeleteChild(JsonEditNode child)
    {
        if (child.Parent is null) return false; // never delete the root
        var parent = child.Parent;
        var index = parent.Children.IndexOf(child);
        parent.Children.Remove(child);
        RefreshSiblings(parent);
        SyncTextFromTree();
        UndoRedo.Push(new DeleteChildAction(this, parent, child, index));
        RaiseChanged();
        return true;
    }

    public bool MoveChild(JsonEditNode child, int offset)
    {
        var parent = child.Parent;
        if (parent is null || parent.Children.Count < 2) return false;
        var oldIndex = parent.Children.IndexOf(child);
        var newIndex = oldIndex + offset;
        if (newIndex < 0 || newIndex >= parent.Children.Count) return false;
        parent.Children.Move(oldIndex, newIndex);
        RefreshSiblings(parent);
        SyncTextFromTree();
        UndoRedo.Push(new MoveChildAction(this, parent, child, oldIndex, newIndex));
        RaiseChanged();
        return true;
    }

    /// <summary>Changes an object member's key (records a mergeable undo action).</summary>
    public void SetKey(JsonEditNode node, string newKey)
    {
        if (node.Parent?.Kind != JsonNodeKind.Object) return;
        var oldKey = node.Key;
        if (oldKey == newKey) return;
        node.Key = newKey;
        SyncTextFromTree();
        UndoRedo.Push(new ChangeKeyAction(this, node, oldKey, newKey));
        RaiseChanged();
    }

    /// <summary>Changes a string or number value (records a mergeable undo action).</summary>
    public void SetValueText(JsonEditNode node, string text)
    {
        string old;
        switch (node.Kind)
        {
            case JsonNodeKind.String:
                old = node.StringValue;
                if (old == text) return;
                node.StringValue = text;
                break;
            case JsonNodeKind.Number:
                old = node.NumberText;
                if (old == text) return;
                node.NumberText = text;
                break;
            default:
                return;
        }
        SyncTextFromTree();
        UndoRedo.Push(new ChangeValueAction(this, node, old, text));
        RaiseChanged();
    }

    /// <summary>Changes a boolean value (records an undo action).</summary>
    public void SetBoolValue(JsonEditNode node, bool value)
    {
        if (node.Kind != JsonNodeKind.Boolean || node.BoolValue == value) return;
        var old = node.BoolValue;
        node.BoolValue = value;
        SyncTextFromTree();
        UndoRedo.Push(new ChangeBoolAction(this, node, old, value));
        RaiseChanged();
    }

    private static void RefreshSiblings(JsonEditNode parent)
    {
        foreach (var c in parent.Children)
            c.RefreshDisplay();
    }

    // ---- Validation ----

    /// <summary>
    /// Validates the tree. Returns null when valid, otherwise the first error
    /// with a JSON-path prefix (e.g. 'at /users[2]: duplicate key "id"').
    /// </summary>
    public string? Validate() => ValidateNode(Root, "");

    private string? ValidateNode(JsonEditNode node, string path)
    {
        switch (node.Kind)
        {
            case JsonNodeKind.Object:
                var seen = new HashSet<string>();
                foreach (var child in node.Children)
                {
                    var childPath = path + "/" + child.Key;
                    if (child.Key.Length == 0)
                        return $"at {DisplayPath(childPath)}: empty key";
                    if (!seen.Add(child.Key))
                        return $"at {DisplayPath(childPath)}: duplicate key \"{child.Key}\"";
                    var err = ValidateNode(child, childPath);
                    if (err is not null) return err;
                }
                break;

            case JsonNodeKind.Array:
                for (var i = 0; i < node.Children.Count; i++)
                {
                    var err = ValidateNode(node.Children[i], $"{path}[{i}]");
                    if (err is not null) return err;
                }
                break;

            case JsonNodeKind.Number:
                if (!JsonNumberRegex.IsMatch(node.NumberText))
                    return $"at {DisplayPath(path)}: invalid number \"{node.NumberText}\"";
                break;
        }
        return null;
    }

    private static string DisplayPath(string path) => path.Length == 0 ? "root" : path;

    // ---- Serialization ----

    /// <summary>
    /// Serializes the tree. indent &gt; 0 produces pretty-printed output with that many
    /// spaces per level; indent 0 produces compact (minified) output.
    /// Numbers keep their raw text.
    /// </summary>
    public string Serialize(int indent = 2)
    {
        var sb = new StringBuilder();
        WriteNode(Root, indent, 0, sb);
        return sb.ToString();
    }

    private static void WriteNode(JsonEditNode node, int indent, int level, StringBuilder sb)
    {
        var compact = indent <= 0;
        var pad = compact ? "" : new string(' ', indent * level);
        var innerPad = compact ? "" : new string(' ', indent * (level + 1));

        switch (node.Kind)
        {
            case JsonNodeKind.Object:
                if (node.Children.Count == 0) { sb.Append("{}"); break; }
                sb.Append('{');
                if (!compact) sb.Append('\n');
                for (var i = 0; i < node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    if (!compact) sb.Append(innerPad);
                    sb.Append(QuoteString(child.Key)).Append(compact ? ":" : ": ");
                    WriteNode(child, indent, level + 1, sb);
                    if (i < node.Children.Count - 1) sb.Append(',');
                    if (!compact) sb.Append('\n');
                }
                if (!compact) sb.Append(pad);
                sb.Append('}');
                break;

            case JsonNodeKind.Array:
                if (node.Children.Count == 0) { sb.Append("[]"); break; }
                sb.Append('[');
                if (!compact) sb.Append('\n');
                for (var i = 0; i < node.Children.Count; i++)
                {
                    if (!compact) sb.Append(innerPad);
                    WriteNode(node.Children[i], indent, level + 1, sb);
                    if (i < node.Children.Count - 1) sb.Append(',');
                    if (!compact) sb.Append('\n');
                }
                if (!compact) sb.Append(pad);
                sb.Append(']');
                break;

            case JsonNodeKind.String:
                sb.Append(QuoteString(node.StringValue));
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

    // ---- Text replacement (text view commits, reformat, minify) ----

    /// <summary>
    /// Applies fully-replaced text (already validated by the caller path or generated
    /// internally). Records one undo entry; clears nothing else.
    /// </summary>
    public void ReplaceText(string text)
    {
        var old = CurrentText;
        if (old == text) return;
        ApplyTextCore(text);
        UndoRedo.Push(new TextReplaceAction(this, old, text));
        RaiseChanged();
    }

    /// <summary>Replaces the tree and current text from validated JSON. Does not fire Changed.</summary>
    internal void ApplyTextCore(string text)
    {
        CurrentText = text;
        ParseIntoRoot(text);
    }

    // ---- Saving ----

    /// <summary>
    /// Saves the document. Unedited documents write back the original text verbatim;
    /// edited documents write the current serialized text.
    /// </summary>
    public void Save(string? path = null)
    {
        var target = path ?? FilePath
            ?? throw new InvalidOperationException("Document has no file path; use Save As.");
        var error = Validate();
        if (error is not null)
            throw new InvalidOperationException(error);

        System.IO.File.WriteAllText(target, CurrentText, Encoding);
        FilePath = target;
        _originalText = CurrentText;
    }

    // ---- Undo actions ----

    private sealed class AddChildAction(JsonFileDocument doc, JsonEditNode parent, JsonEditNode child, int index)
        : IEditAction
    {
        public void Undo()
        {
            parent.Children.Remove(child);
            RefreshSiblingsQuiet(parent);
            doc.SyncTextFromTree();
        }
        public void Redo()
        {
            parent.Children.Insert(Math.Min(index, parent.Children.Count), child);
            RefreshSiblingsQuiet(parent);
            doc.SyncTextFromTree();
        }
        private static void RefreshSiblingsQuiet(JsonEditNode parent)
        {
            foreach (var c in parent.Children) c.RefreshDisplay();
        }
    }

    private sealed class DeleteChildAction(JsonFileDocument doc, JsonEditNode parent, JsonEditNode child, int index)
        : IEditAction
    {
        public void Undo()
        {
            parent.Children.Insert(Math.Min(index, parent.Children.Count), child);
            foreach (var c in parent.Children) c.RefreshDisplay();
            doc.SyncTextFromTree();
        }
        public void Redo()
        {
            parent.Children.Remove(child);
            foreach (var c in parent.Children) c.RefreshDisplay();
            doc.SyncTextFromTree();
        }
    }

    private sealed class MoveChildAction(JsonFileDocument doc, JsonEditNode parent, JsonEditNode child, int oldIndex, int newIndex)
        : IEditAction
    {
        public void Undo()
        {
            parent.Children.Move(parent.Children.IndexOf(child), oldIndex);
            foreach (var c in parent.Children) c.RefreshDisplay();
            doc.SyncTextFromTree();
        }
        public void Redo()
        {
            parent.Children.Move(parent.Children.IndexOf(child), newIndex);
            foreach (var c in parent.Children) c.RefreshDisplay();
            doc.SyncTextFromTree();
        }
    }

    private sealed class ChangeKeyAction(JsonFileDocument doc, JsonEditNode node, string oldKey, string newKey)
        : IMergeableEditAction
    {
        private string _newKey = newKey;
        public string MergeKey => "key:" + node.GetHashCode();
        public void MergeFrom(IEditAction newer)
        {
            if (newer is ChangeKeyAction k) _newKey = k._newKey;
        }
        public void Undo()
        {
            node.Key = oldKey;
            doc.SyncTextFromTree();
        }
        public void Redo()
        {
            node.Key = _newKey;
            doc.SyncTextFromTree();
        }
    }

    private sealed class ChangeValueAction(JsonFileDocument doc, JsonEditNode node, string oldValue, string newValue)
        : IMergeableEditAction
    {
        private string _newValue = newValue;
        public string MergeKey => "value:" + node.GetHashCode();
        public void MergeFrom(IEditAction newer)
        {
            if (newer is ChangeValueAction v) _newValue = v._newValue;
        }
        public void Undo()
        {
            Apply(node, oldValue);
            doc.SyncTextFromTree();
        }
        public void Redo()
        {
            Apply(node, _newValue);
            doc.SyncTextFromTree();
        }
        private static void Apply(JsonEditNode node, string text)
        {
            if (node.Kind == JsonNodeKind.String) node.StringValue = text;
            else if (node.Kind == JsonNodeKind.Number) node.NumberText = text;
        }
    }

    private sealed class ChangeBoolAction(JsonFileDocument doc, JsonEditNode node, bool oldValue, bool newValue)
        : IEditAction
    {
        public void Undo() { node.BoolValue = oldValue; doc.SyncTextFromTree(); }
        public void Redo() { node.BoolValue = newValue; doc.SyncTextFromTree(); }
    }

    private sealed class TextReplaceAction(JsonFileDocument doc, string oldText, string newText)
        : IEditAction
    {
        public void Undo() => doc.ApplyTextCore(oldText);
        public void Redo() => doc.ApplyTextCore(newText);
    }
}