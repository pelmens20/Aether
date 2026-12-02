using Aether.Core;
using Aether.Services;

namespace Aether.Launcher;

public static class LibraryScanService
{
    public sealed record ScanResult(
        int SteamAdded, int EpicAdded, int ShortcutAdded,
        int BattleNetAdded, int UbisoftAdded, int EaAdded, int TotalAdded);

    public static ScanResult ScanAll(bool includeShortcuts = true, bool includeExtraStores = true)
    {
        var lib = SettingsService.Current.Library;
        var existing = new HashSet<string>(
            lib.Where(x => !string.IsNullOrWhiteSpace(x.Path)).Select(x => x.Path),
            StringComparer.OrdinalIgnoreCase);

        int AddNew(IEnumerable<LibraryItemDto> items)
        {
            var n = 0;
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Path) || existing.Contains(item.Path))
                    continue;
                lib.Add(item);
                existing.Add(item.Path);
                n++;
            }
            return n;
        }

        var steam = 0; var epic = 0; var shortcuts = 0; var bnet = 0; var ubi = 0; var ea = 0;
        try { steam = AddNew(SteamScanner.Scan()); } catch (Exception ex) { LogService.Error("Steam scan", ex); }
        try { epic = AddNew(EpicScanner.Scan()); } catch (Exception ex) { LogService.Error("Epic scan", ex); }
        if (includeShortcuts)
        {
            try { shortcuts = AddNew(ShortcutScanner.Scan()); } catch (Exception ex) { LogService.Error("Shortcut scan", ex); }
        }
        if (includeExtraStores)
        {
            try { bnet = AddNew(BattleNetScanner.Scan()); } catch (Exception ex) { LogService.Error("BattleNet scan", ex); }
            try { ubi = AddNew(UbisoftScanner.Scan()); } catch (Exception ex) { LogService.Error("Ubisoft scan", ex); }
            try { ea = AddNew(EaAppScanner.Scan()); } catch (Exception ex) { LogService.Error("EA scan", ex); }
        }

        SettingsService.Current.LastLibraryScanUtc = DateTime.UtcNow;
        SettingsService.Save();
        var total = steam + epic + shortcuts + bnet + ubi + ea;
        LogService.Info($"ScanAll: +{total} (steam {steam}, epic {epic}, lnk {shortcuts}, bnet {bnet}, ubi {ubi}, ea {ea})");
        return new ScanResult(steam, epic, shortcuts, bnet, ubi, ea, total);
    }
}
