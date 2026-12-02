using System.Threading;
using System.Threading.Tasks;
using Aether.Core;

namespace Aether.Launcher;

/// <summary>Compatibility facade; all additional-store discovery uses the guarded shared pipeline.</summary>
public static class EaAppScanner
{
    public static List<LibraryItemDto> Scan() => Scan(CancellationToken.None);

    public static List<LibraryItemDto> Scan(CancellationToken cancellationToken) =>
        AdditionalStoreScanner.ScanEaApp(cancellationToken);

    public static Task<List<LibraryItemDto>> ScanAsync(CancellationToken cancellationToken = default) =>
        AdditionalStoreScanner.ScanEaAppAsync(cancellationToken);
}
