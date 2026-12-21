# Build Instructions

Everything the build uses stays inside the project folder. Nothing is installed on Windows.

## Once: the .NET SDK

Download the .NET SDK 10.0.405 for Windows x64 as a **zip** (not the installer) from https://dotnet.microsoft.com/download/dotnet/10.0, check its SHA-512 against the one on that page, and unpack it into `.tools\dotnet`, so that `.tools\dotnet\dotnet.exe` exists.

## Tasks

Run these in Git Bash from the project folder:

| Task | Command | Result |
|---|---|---|
| Build the program | `bash build/publish.sh` | `build\publish\GstBilling.exe`, about 135 MB with its own .NET runtime |
| Run the automated tests | `bash build/test.sh` | The unit and database tests |
| Run the first-start window test | `powershell -ExecutionPolicy Bypass -File tests/ui/first-run.ps1 -Shots <folder>` | Checks and screenshots |
| Run the billing window test | `powershell -ExecutionPolicy Bypass -File tests/ui/billing.ps1 -Shots <folder>` | Checks and screenshots |
| Photograph every screen | `powershell -ExecutionPolicy Bypass -File tests/ui/gallery.ps1 -Shots <folder>` | Screenshots at three window sizes, with invented sample data |
| Draw the built-in pictures again | `powershell -ExecutionPolicy Bypass -File branding/make-generic-brand.ps1` | The logo, splash and icon in `src\Billing.App\Assets` |

Run the window tests and the photographs one after the other, with the program closed, and don't use the computer meanwhile.

## Build tools

- Packages come from nuget.org into `.tools\packages`. Exact versions are fixed in the `packages.lock.json` files.
- `build\env.sh` and `build\env.ps1` keep caches and temporary files inside `.tools`. Load one of them before using `dotnet` directly.

`env.ps1` also changes the profile folder for that PowerShell window, so close the window when you finish.

## Your own logo

Put `logo.png` (wide, about 464 × 436, transparent or navy background) and `emblem.png` (square) in a `logo` folder next to `database`. The program shows them instead of the built-in pictures. The folder is not part of the repository.
