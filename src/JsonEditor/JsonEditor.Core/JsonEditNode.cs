using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace JsonEditor.Core;

public enum JsonNodeKind { Object, Array, String, Number, Boolean, Null }

/// <summary>
/// A mutable node in the editable JSON document tree. Objects hold keyed children,
/// arrays hold indexed children, scalars hold a typed value. Raises change
/// notifications so the WPF tree and editor panel stay in sync.
/// </summary>
public sealed class JsonEditNode : INotifyPropertyChanged
{
    public JsonEditNode? Parent { get; }
    public JsonNodeKind Kind { get; }

    /// <summary>Object members and array items. Empty for scalars.</summary>
    public ObservableCollection<JsonEditNode> Children { get; } = [];

    private string _key = "";
    /// <summary>Property name (object member). Ignored for array items.</summary>
    public string Key
    {
        get => _key;
        set
        {
            if (_key == value) return;
            _key = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(KeyDisplay));
        }
    }

    private string _stringValue = "";
    /// <summary>Decoded string value (no quotes, escapes resolved).</summary>
    public string StringValue
    {
        get => _stringValue;
        set
        {
            if (_stringValue == value) return;
            _stringValue = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ValueDisplay));
        }
    }

    private string _numberText = "0";
    /// <summary>Raw number text, preserved verbatim for fidelity (e.g. "1.0" stays "1.0").</summary>
    public string NumberText
    {
        get => _numberText;
        set
        {
            if (_numberText == value) return;
            _numberText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ValueDisplay));
        }
    }

    private bool _boolValue;
    public bool BoolValue
    {
        get => _boolValue;
        set
        {
            if (_boolValue == value) return;
            _boolValue = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BoolText));
            OnPropertyChanged(nameof(ValueDisplay));
        }
    }

    public string BoolText => _boolValue ? "true" : "false";

    public bool IsContainer => Kind is JsonNodeKind.Object or JsonNodeKind.Array;

    /// <summary>Property name for object members; "[i]" for array items; "" for root.</summary>
    public string KeyDisplay
    {
        get
        {
            if (Parent is null) return "";
            return Parent.Kind == JsonNodeKind.Array
                ? $"[{Parent.Children.IndexOf(this)}]"
                : _key;
        }
    }

    /// <summary>Rendered value: scalar text, or "{ n keys }" / "[ n items ]" for containers.</summary>
    public string ValueDisplay => Kind switch
    {
        JsonNodeKind.Object => $"{{ {Count(Children.Count, "key")} }}",
        JsonNodeKind.Array => $"[ {Count(Children.Count, "item")} ]",
        JsonNodeKind.String => _stringValue,
        JsonNodeKind.Number => _numberText,
        JsonNodeKind.Boolean => BoolText,
        _ => "null",
    };

    /// <summary>Lower-case kind name used by XAML DataTriggers for syntax coloring.</summary>
    public string KindName => Kind.ToString().ToLowerInvariant();

    /// <summary>Human-readable label (also used as the UIA Name for tree items).</summary>
    public override string ToString() =>
        KeyDisplay.Length > 0 ? KeyDisplay + ": " + ValueDisplay : ValueDisplay;

    public JsonEditNode(JsonEditNode? parent, JsonNodeKind kind)
    {
        Parent = parent;
        Kind = kind;
    }

    /// <summary>Re-raises display notifications (used after sibling add/remove/move).</summary>
    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(KeyDisplay));
        OnPropertyChanged(nameof(ValueDisplay));
    }

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}