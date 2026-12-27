# Project Instructions for DecklinkSwitcher

## Build Rule
- Whenever building or compiling this project, ALWAYS execute `build.ps1` via PowerShell:
  `powershell -ExecutionPolicy Bypass -File .\build.ps1`
- Do NOT run bare `dotnet build` as the final build step.

## Auto-Launch After Build Rule
- After every new successful build, ALWAYS open/launch the newly built `DecklinkSwitcher_*.exe` (do NOT pass `-NoLaunch` to `build.ps1` unless the user explicitly asks not to launch it).
- If for any reason the executable did not launch during `build.ps1`, start the latest `DecklinkSwitcher_*.exe` in `bin\Release\net10.0-windows\win-x64\` explicitly before finishing.

