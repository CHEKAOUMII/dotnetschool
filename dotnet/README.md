# Pencil2 .NET Solution (dotnet)

## Overview
Primary .NET 10 solution directory containing the C# desktop codebase (`src/`), auxiliary diagnostic and migration tools (`tools/`), test fixtures (`fixtures/`), and unit/integration test suites (`tests/`).

## Subdirectories & Boundaries
- [src](./src/README.md) - Core solution architecture comprising domain models, application use cases, infrastructure persistence, RTL UI design system, and WPF desktop shell.
- [tools](./tools/README.md) - Developer and migration CLI tools including golden fixture generators, synthetic database creators, crash probes, and navigation performance harnesses.
- [fixtures](./fixtures/README.md) - Golden rule engine JSON verification fixtures and synthetic database generation targets.
- [release](./release/README.md) - Windows x64 offline WebView2 Evergreen dependency manifest (`webview2-x64.json`) and release packaging runbook (`package-win-x64.ps1`).
