using Aether.Services;

namespace Aether.Core;

public static class GameSessionService
{
    public static void BeginSession(LibraryItemDto item)
    {
        try
        {
            var sessions = SettingsService.Current.ActiveGameSessions;
            // close any stale session for same item
            sessions.RemoveAll(s => s.LibraryItemId == item.Id);
            sessions.Add(new ActiveGameSessionDto
            {
                LibraryItemId = item.Id,
                Title = item.Title,
                Source = item.Source,
                StartedAtUtc = DateTime.UtcNow,
                LastCheckpointUtc = DateTime.UtcNow,
                AccumulatedSeconds = 0
            });
            SettingsService.Save();
        }
        catch (Exception ex) { LogService.Warn("BeginSession: " + ex.Message); }
    }

    public static void Checkpoint(string libraryItemId, long extraSeconds)
    {
        try
        {
            var s = SettingsService.Current.ActiveGameSessions.FirstOrDefault(x => x.LibraryItemId == libraryItemId);
            if (s is null) return;
            s.AccumulatedSeconds += Math.Max(0, extraSeconds);
            s.LastCheckpointUtc = DateTime.UtcNow;
            SettingsService.Save();
        }
        catch (Exception ex) { LogService.Warn("Checkpoint: " + ex.Message); }
    }

    public static void EndSession(string libraryItemId, long totalExtraSeconds = 0)
    {
        try
        {
            var settings = SettingsService.Current;
            var active = settings.ActiveGameSessions.FirstOrDefault(x => x.LibraryItemId == libraryItemId);
            if (active is null) return;
            active.AccumulatedSeconds += Math.Max(0, totalExtraSeconds);
            var ended = DateTime.UtcNow;
            var duration = Math.Max(active.AccumulatedSeconds,
                (long)Math.Max(0, (ended - active.StartedAtUtc).TotalSeconds));
            settings.GameSessionHistory.Insert(0, new GameSessionHistoryDto
            {
                LibraryItemId = active.LibraryItemId,
                Title = active.Title,
                Source = active.Source,
                StartedAtUtc = active.StartedAtUtc,
                EndedAtUtc = ended,
                DurationSeconds = duration,
                Recovered = false
            });
            if (settings.GameSessionHistory.Count > 200)
                settings.GameSessionHistory = settings.GameSessionHistory.Take(200).ToList();

            var item = settings.Library.FirstOrDefault(x => x.Id == libraryItemId);
            if (item is not null)
                item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds) + duration;

            settings.ActiveGameSessions.RemoveAll(x => x.LibraryItemId == libraryItemId);
            SettingsService.Save();
        }
        catch (Exception ex) { LogService.Warn("EndSession: " + ex.Message); }
    }

    public static void RecoverOrphanSessions()
    {
        try
        {
            var settings = SettingsService.Current;
            if (settings.ActiveGameSessions.Count == 0) return;
            foreach (var active in settings.ActiveGameSessions.ToList())
            {
                var duration = Math.Max(active.AccumulatedSeconds,
                    (long)Math.Max(0, (active.LastCheckpointUtc - active.StartedAtUtc).TotalSeconds));
                settings.GameSessionHistory.Insert(0, new GameSessionHistoryDto
                {
                    LibraryItemId = active.LibraryItemId,
                    Title = active.Title,
                    Source = active.Source,
                    StartedAtUtc = active.StartedAtUtc,
                    EndedAtUtc = active.LastCheckpointUtc,
                    DurationSeconds = duration,
                    Recovered = true
                });
                var item = settings.Library.FirstOrDefault(x => x.Id == active.LibraryItemId);
                if (item is not null)
                    item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds) + duration;
            }
            settings.ActiveGameSessions.Clear();
            SettingsService.Save();
            LogService.Info("Recovered orphan game sessions");
        }
        catch (Exception ex) { LogService.Warn("RecoverOrphanSessions: " + ex.Message); }
    }
}
