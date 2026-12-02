using System;
using System.Collections.Generic;
using System.Linq;
using Aether.Core;

namespace Aether.Models;

public sealed class LibraryItemViewModel
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Path { get; init; } = "";
    public string? LaunchUri { get; init; }
    public bool LaunchViaUri { get; init; } = true;
    public string? LaunchArguments { get; init; }
    public string Category { get; init; } = "Games";
    public string ItemType { get; init; } = "game";
    public bool IsFavorite { get; init; }
    public bool IsHidden { get; init; }
    public string Source { get; init; } = "manual";
    public long PlayTimeSeconds { get; init; }
    public DateTime? LastLaunchedUtc { get; init; }
    public string? Genres { get; init; }
    public string? Developer { get; init; }
    public string? Publisher { get; init; }
    public string? ShortDescription { get; init; }
    public IReadOnlyList<string> AvailableSources { get; init; } = Array.Empty<string>();
    public IReadOnlyList<StoreLaunchOptionDto> AlternateLaunches { get; init; } = Array.Empty<StoreLaunchOptionDto>();

    public string PlayTimeDisplay =>
        PlayTimeSeconds <= 0 ? "" :
        PlayTimeSeconds < 3600 ? $"{Math.Max(1, PlayTimeSeconds / 60)} мин" :
        $"{PlayTimeSeconds / 3600.0:0.#} ч";

    public string FavoriteMark => IsFavorite ? "★" : "";

    public string MetadataDisplay
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Developer)) parts.Add(Developer!);
            if (!string.IsNullOrWhiteSpace(Publisher) &&
                !string.Equals(Publisher, Developer, StringComparison.OrdinalIgnoreCase))
                parts.Add(Publisher!);
            return string.Join(" · ", parts);
        }
    }

    public string MetadataToolTip
    {
        get
        {
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(ShortDescription)) lines.Add(ShortDescription!);
            if (!string.IsNullOrWhiteSpace(Developer)) lines.Add("Разработчик: " + Developer);
            if (!string.IsNullOrWhiteSpace(Publisher)) lines.Add("Издатель: " + Publisher);
            if (!string.IsNullOrWhiteSpace(Genres)) lines.Add("Жанры: " + Genres);
            if (AvailableSources.Count > 0) lines.Add("Источники: " + string.Join(", ", AvailableSources));
            return string.Join(Environment.NewLine, lines);
        }
    }

    public string AlternateStoreDisplay
    {
        get
        {
            if (AlternateLaunches.Count == 0) return "";
            return "Также: " + string.Join(", ",
                AlternateLaunches.Select(a => string.IsNullOrWhiteSpace(a.DisplayName) ? a.Source : a.DisplayName));
        }
    }

    public static LibraryItemViewModel FromDto(LibraryItemDto dto)
    {
        var itemType = dto.ItemType;
        if (string.IsNullOrWhiteSpace(itemType))
            itemType = string.Equals(dto.Category, "Apps", StringComparison.OrdinalIgnoreCase) ? "app" : "game";

        var sources = new List<string>();
        if (!string.IsNullOrWhiteSpace(dto.Source))
            sources.Add(dto.Source);
        foreach (var alt in dto.AlternateLaunches ?? new List<StoreLaunchOptionDto>())
        {
            if (!string.IsNullOrWhiteSpace(alt.Source) &&
                !sources.Any(s => string.Equals(s, alt.Source, StringComparison.OrdinalIgnoreCase)))
                sources.Add(alt.Source);
        }

        return new LibraryItemViewModel
        {
            Id = dto.Id,
            Title = dto.Title,
            Path = dto.Path,
            LaunchUri = dto.LaunchUri,
            LaunchViaUri = dto.LaunchViaUri,
            LaunchArguments = dto.LaunchArguments,
            Category = dto.Category,
            ItemType = itemType,
            IsFavorite = dto.IsFavorite,
            IsHidden = dto.IsHidden,
            Source = dto.Source,
            PlayTimeSeconds = dto.PlayTimeSeconds,
            LastLaunchedUtc = dto.LastLaunchedUtc,
            Genres = dto.Genres ?? "",
            Developer = dto.Developer,
            Publisher = dto.Publisher,
            ShortDescription = dto.ShortDescription,
            AvailableSources = sources,
            AlternateLaunches = (dto.AlternateLaunches ?? new List<StoreLaunchOptionDto>()).ToList()
        };
    }
}
