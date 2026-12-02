# Stage 3.9 — Game process lifecycle and safe priority management

## What changed

Earlier launch code raised priority on the process returned by `Process.Start`. For URI launches this can be a store/protocol handler rather than the game. It also had no reliable process-instance identity and no restoration path.

Stage 3.9 moves priority handling into `GameSessionTracker`. A candidate must first match the tracked install directory or the exact expected executable. The tracker records PID, UTC creation time and full executable path from the same `Process` object. `GameProcessIdentity` uses PID plus creation-time ticks, so a later process that reuses the same PID is not mistaken for the original process.

Before raising priority, `PerformanceService` reopens the process by PID and revalidates the creation time and executable path. The original priority is captured in a disposable lease. When the exact process is no longer observed for the configured grace period, the profile changes away from Max, the session ends, or Aether shuts down, the lease attempts to restore the original value. Restoration is skipped if the PID now belongs to another process, the executable path changed, the process exited, or its priority is no longer `AboveNormal` (to avoid overwriting a subsequent change made by another actor).

## Regression coverage added

- PID + same creation time matches.
- Same PID + different creation time does not match.
- Different PID does not match.
- Equivalent UTC/local representations normalize consistently.
- A stale process creation timestamp cannot be boosted.
- A mismatched executable path cannot be boosted.

The regression tests use the isolated temporary Aether data root from Stage 3.8.5. They do not intentionally raise the test process priority.

## Boundaries and limitations

This remains best-effort process matching. It cannot safely infer game processes outside the known install directory, and protected processes may not expose `MainModule` or `StartTime`. Bootstrapper processes are not automatically treated as game processes. `AboveNormal` does not guarantee FPS improvement; no CPU affinity, power plan, Windows service, antivirus, driver or registry changes are made.

## Windows acceptance still required

Run on Windows 10/11 with .NET 8 SDK:

```powershell
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
```

Then test direct EXE and URI launches, games with a bootstrapper/child process, multiple simultaneous game processes, process exit, Aether shutdown while a game is running, and a user/third-party priority change after Aether applies its boost. Static validation is not a substitute for this runtime acceptance.
