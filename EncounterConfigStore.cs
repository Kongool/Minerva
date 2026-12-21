using System;
using System.IO;

namespace Minerva;

/// <summary>
/// Persists the encounter <see cref="ConfigRoot"/> to its own file, so a corrupt encounter file does not cost the
/// plugin config. Saves wait on a dirty flag: dragging a slider fires a change per frame.
/// </summary>
public sealed class EncounterConfigStore : IDisposable
{
    private const string FileName = "EncounterSettings.json";

    private readonly ConfigRoot config;
    private readonly string path;
    private bool dirty;

    public EncounterConfigStore(ConfigRoot config, string directory)
    {
        this.config = config;
        this.path = Path.Combine(directory, FileName);
        this.Load();
        this.config.Modified += this.OnModified;
    }

    private void OnModified() => this.dirty = true;

    private void Load()
    {
        if (!File.Exists(this.path))
            return;
        try
        {
            this.config.LoadFrom(File.ReadAllText(this.path), msg => Service.Log.Warning($"[EncounterSettings] {msg}"));
        }
        catch (IOException ex)
        {
            Service.Log.Error(ex, "Could not read encounter settings; keeping defaults.");
        }
        catch (UnauthorizedAccessException ex)
        {
            Service.Log.Error(ex, "Could not read encounter settings; keeping defaults.");
        }
    }

    /// <summary>Write out if anything changed since the last call. Cheap when nothing has.</summary>
    public void Flush()
    {
        if (!this.dirty)
            return;
        this.dirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
            File.WriteAllText(this.path, this.config.SaveToString());
        }
        catch (IOException ex)
        {
            Service.Log.Error(ex, "Could not save encounter settings.");
        }
        catch (UnauthorizedAccessException ex)
        {
            Service.Log.Error(ex, "Could not save encounter settings.");
        }
    }

    public void Dispose()
    {
        this.config.Modified -= this.OnModified;
        this.Flush();
    }
}
