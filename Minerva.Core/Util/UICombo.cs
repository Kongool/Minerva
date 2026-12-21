namespace Minerva;

using System.Reflection;

/// <summary>The config-UI helpers ported modules name: only the parts that need no ImGui, as Minerva.Core is Dalamud-free.</summary>
public static class UICombo
{
    /// <summary>An enum member's label: its <see cref="PropertyDisplayAttribute"/> if it has one, else the member name.</summary>
    public static string EnumString(Enum v)
    {
        var name = v.ToString();
        return v.GetType().GetField(name)?.GetCustomAttribute<PropertyDisplayAttribute>()?.Label ?? name;
    }
}
