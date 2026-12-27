# Project Rules for DecklinkSwitcher

## Build Rule
- Whenever building or compiling this project, ALWAYS use `build.ps1` via PowerShell:
  `powershell -ExecutionPolicy Bypass -File .\build.ps1`
- Do NOT run bare `dotnet build` as the final build step. `build.ps1` handles:
  1. Stopping any running instances of DecklinkSwitcher to prevent file locking errors (`MSB3027` / `MSB3021`).
  2. Compiling the project (Release by default).
  3. Generating the versioned, timestamped executable in `bin\Release\net10.0-windows\win-x64\`.
  4. Launching the newly built executable automatically.

## Auto-Launch After Build Rule
- After every new successful build, ALWAYS open/launch the newly built `DecklinkSwitcher_*.exe` (do NOT pass `-NoLaunch` to `build.ps1` unless the user explicitly asks not to launch it).
- If for any reason the executable did not launch during `build.ps1`, start the latest `DecklinkSwitcher_*.exe` in `bin\Release\net10.0-windows\win-x64\` explicitly before finishing.

