# Contributing to Cooling-chan

Thanks for helping! Bug reports, hardware reports from other Acer models and pull requests are all welcome.

## Before you start

- Search the [existing issues](https://github.com/Teyocesu/CoolingChan/issues) first.
- For anything bigger than a small fix, open an issue to discuss it before writing code.
- **Hardware reports are especially useful.** If you have a Nitro or Predator that is not listed in the README, please open an issue with your model and what works.

## Development setup

Requirements: Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/Teyocesu/CoolingChan.git
cd CoolingChan
dotnet build
dotnet test
```

Run the app with simulated sensors (no admin rights or Acer hardware needed, separate data files):

```powershell
dotnet run --project src/CoolingChan -- --demo
```

Running against real hardware needs administrator rights, because the Acer WMI interface only answers elevated processes.

## Guidelines

- **Safety first.** Changes that touch fan control must keep the safety rules in [docs/BRAIN.md](docs/BRAIN.md#safety-rules): fans back to Auto on exit or sensor loss, MAX at the limits, never below the floor.
- **Add a test** for every bug fix and behaviour change. Tests that touch process-wide state (`Settings.Folder`, the WinForms sync context) belong to the `SharedStateCollection`.
- **Keep it light.** The app aims for well under 1 % CPU in the background; avoid polling loops and heavy dependencies.
- **Text in English** for code, comments, commits and docs. User-facing strings go in `Core/Strings.cs` in both English and Spanish.
- Follow the existing style; `.editorconfig` covers the basics.

## Pull requests

1. Fork the repository and create a branch from `main`.
2. Make your change with tests, and run `dotnet test`.
3. Describe what changed and how you tested it; mention the issue it fixes (`Fixes #123`).

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
