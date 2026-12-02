# Stage 3.8 — Plugin Manager and Diagnostic Export

## Plugin manager

1. Start Aether and open **Менеджер плагинов** in the right panel.
2. An empty plugin folder is valid; the list should show the empty state.
3. Copy a trusted sample plugin into `%LOCALAPPDATA%\Aether\Plugins\<plugin-id>` with `plugin.json` and the entry DLL. Keep `enabled` false initially.
4. Confirm the plugin appears with its ID, version and state.
5. Enable it and confirm the UI says that activation requires an Aether restart.
6. Restart Aether and confirm the plugin loads; reopen the manager and confirm the state.
7. Disable it, restart, and confirm it is not loaded.
8. Test malformed manifests, a missing DLL, an ID/folder mismatch, a reparse-point folder and a manifest over 32 KB. Invalid entries must be visible but not toggleable.

The manager edits only `plugin.json`. It does not install, update, hot-load or unload assemblies. A plugin executes with the current user's privileges; this is not a sandbox.

## Diagnostic export

1. Click **Экспорт диагностики** and save the text report.
2. Check that the report contains app/runtime/OS versions, aggregate library counts, store identifiers, performance snapshot and plugin counts.
3. Confirm that game titles, absolute install paths, Windows account name, machine name, settings contents and log contents are absent.
4. Open the report in a text editor and verify it is UTF-8.

## Static checks

- Parse every XAML file as XML.
- Validate that all newly added click handlers exist in code-behind.
- Validate the new plugin catalog descriptor and manager calls.
- Validate that diagnostic report fields are aggregate-only.
- Run a clean Windows build: `dotnet clean`, `dotnet restore`, `dotnet build -c Release --no-incremental`.

## Known limits

- Plugin enable/disable changes take effect after restart.
- There is no plugin marketplace, signature verification, permissions model or process sandbox.
- Temperature sensors are not included in this stage.
- The diagnostic report does not attach logs or settings files by design.
