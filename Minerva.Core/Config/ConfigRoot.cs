namespace Minerva;

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Every <see cref="ConfigNode"/> in the assembly, one instance each, found by reflection. Ported in spirit
/// from BossmodReborn's <c>ConfigRoot</c> (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// Without a config file it hands out defaulted nodes; loading copies values in and never replaces an instance.
/// </summary>
public sealed class ConfigRoot
{
    /// <summary>The process-wide root. The plugin points its own config file at this; everything else uses defaults.</summary>
    public static ConfigRoot Instance { get; } = new();

    private readonly Dictionary<Type, ConfigNode> nodes = [];

    /// <summary>Fired when any node changes, so the owner can persist.</summary>
    public event Action? Modified;

    public ConfigRoot() => this.Discover(typeof(ConfigRoot).Assembly);

    /// <summary>Registers an assembly's concrete nodes. The plugin calls it again with its own, where modules live.</summary>
    public void Discover(Assembly asm)
    {
        foreach (var t in LoadableTypes(asm))
        {
            if (t.IsAbstract || !t.IsSubclassOf(typeof(ConfigNode)) || this.nodes.ContainsKey(t))
                continue;
            if (t.GetConstructor(Type.EmptyTypes) == null)
                continue;
            var node = (ConfigNode)Activator.CreateInstance(t)!;
            node.Modified += _ => this.Modified?.Invoke();
            this.nodes[t] = node;
        }
    }

    /// <summary>This node's single instance, created with defaults if the registry has not seen it.</summary>
    public T Get<T>() where T : ConfigNode, new()
    {
        if (!this.nodes.TryGetValue(typeof(T), out var node))
        {
            node = new T();
            node.Modified += _ => this.Modified?.Invoke();
            this.nodes[typeof(T)] = node;
        }
        return (T)node;
    }

    /// <summary>Every registered node, for the settings window to render.</summary>
    public IEnumerable<ConfigNode> Nodes => this.nodes.Values;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
    };

    /// <summary>
    /// Layers saved values over the defaults, keyed by node type name. Unknown keys and unreadable nodes are skipped.
    /// </summary>
    public void LoadFrom(string json, Action<string>? onError = null)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException ex)
        {
            onError?.Invoke($"config is not valid JSON, keeping defaults: {ex.Message}");
            return;
        }
        if (root == null)
            return;

        var byName = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var t in this.nodes.Keys)
            byName[t.FullName ?? t.Name] = t;

        foreach (var (key, value) in root)
        {
            if (value == null || !byName.TryGetValue(key, out var type))
                continue;
            try
            {
                if (JsonSerializer.Deserialize(value.ToJsonString(), type, SerializerOptions) is ConfigNode loaded)
                    CopyFields(loaded, this.nodes[type]);
            }
            catch (JsonException ex)
            {
                onError?.Invoke($"config node '{key}' could not be read, keeping its defaults: {ex.Message}");
            }
        }
    }

    public string SaveToString()
    {
        var root = new JsonObject();
        foreach (var (type, node) in this.nodes)
            root[type.FullName ?? type.Name] = JsonNode.Parse(JsonSerializer.Serialize(node, type, SerializerOptions));
        return root.ToJsonString(SerializerOptions);
    }

    // Copied into the existing instance: modules hold the node they captured in their constructor.
    private static void CopyFields(ConfigNode from, ConfigNode to)
    {
        foreach (var f in to.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (!f.IsInitOnly)
                f.SetValue(to, f.GetValue(from));
    }

    // GetTypes() throws on the plugin assembly's Dalamud-dependent types when run headless; use those that loaded.
    private static IEnumerable<Type> LoadableTypes(Assembly asm)
    {
        try
        {
            return asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}
