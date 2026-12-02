using System.Threading;
using Aether.Core;

namespace Aether.Launcher;

/// <summary>Compatibility facade; all additional-store discovery uses the guarded shared pipeline.</summary>
public static class UbisoftScanner
{
    public static List<LibraryItemDto> Scan() => Scan(CancellationToken.None);

    public static List<LibraryItemDto> Scan(CancellationToken cancellationToken) =>
        AdditionalStoreScanner.ScanUbisoftConnect(cancellationToken);
}
