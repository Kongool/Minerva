namespace Minerva;

/// <summary>How a config node is presented in the settings window.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ConfigDisplayAttribute : Attribute
{
    public string? Name { get; set; }
    public int Order { get; set; }

    /// <summary>Node this one nests under, so an expansion's fights group together.</summary>
    public Type? Parent { get; set; }

    public string[]? Tags { get; set; }
}

/// <summary>Label and tooltip for one config field. Only fields carrying it appear in the settings window.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PropertyDisplayAttribute(string label, uint color = default, string tooltip = "", bool separator = false, string[]? tags = null) : Attribute
{
    public string Label { get; } = label;
    public uint Color { get; } = color == default ? Colors.Text : color;
    public string Tooltip { get; } = tooltip;
    public bool Separator { get; } = separator;
    public string[] Tags { get; } = tags ?? [];
}

/// <summary>Show an int or bool field as a dropdown of named choices. A bool takes two names, false first.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PropertyComboAttribute(string[] values) : Attribute
{
    public string[] Values { get; } = values;

    public PropertyComboAttribute(string falseText, string trueText) : this([falseText, trueText]) { }
}

/// <summary>Show a float or int field as a slider over the given range.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PropertySliderAttribute(float min, float max) : Attribute
{
    public float Speed { get; set; } = 1f;
    public float Min { get; } = min;
    public float Max { get; } = max;
    public bool Logarithmic { get; set; }
}

/// <summary>Show an int-array field as a reorderable list of the given names.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PropertyStringOrderAttribute(string[] values) : Attribute
{
    public string[] Values { get; } = values;
}

/// <summary>
/// A group of related settings. Ported from BossmodReborn's <c>ConfigNode</c> (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// Settings are public fields, not properties, so a BossmodReborn config file loads unchanged.
/// </summary>
public abstract class ConfigNode
{
    /// <summary>Fired when any field changes, so the root can persist.</summary>
    public event Action<ConfigNode>? Modified;

    public void NotifyModified() => this.Modified?.Invoke(this);
}
