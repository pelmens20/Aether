using System.IO;
using System.Text.Json;
using Aether.Services;

namespace Aether.Core;

public static class LibraryImportExport
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static int Export(string filePath)
    {
        var items = SettingsService.Current.Library ?? new List<LibraryItemDto>();
        var json = JsonSerializer.Serialize(items, Opts);
        File.WriteAllText(filePath, json);
        LogService.Info($"Exported {items.Count} library items to {filePath}");
        return items.Count;
    }

    public static int Import(string filePath, bool merge = true)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Library file not found", filePath);
        var json = File.ReadAllText(filePath);
        var items = JsonSerializer.Deserialize<List<LibraryItemDto>>(json, Opts) ?? new();
        var lib = SettingsService.Current.Library;
        var existing = new HashSet<string>(lib.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
        var added = 0;
        if (!merge)
        {
            lib.Clear();
            existing.Clear();
        }
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Path)) continue;
            if (existing.Contains(item.Path)) continue;
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            lib.Add(item);
            existing.Add(item.Path);
            added++;
        }
        SettingsService.Save();
        LogService.Info($"Imported {added} library items from {filePath}");
        return added;
    }
}
