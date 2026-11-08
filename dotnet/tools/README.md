# tools

## Overview

Auxiliary developer tools, benchmarking harnesses, test diagnostics, and data generators for the Pencil2 solution. This directory houses utilities for golden fixture generation against original Electron JavaScript engines, synthetic Electron-schema database generation, child-process import crash probes, WPF navigation performance profiling, and QuestPDF rendering validation.

## Subdirectories & Boundaries

- GoldenGen: [GoldenGen/README.md](./GoldenGen/README.md) - Runs original Electron JavaScript engines under Node.js to emit golden JSON fixtures for xUnit rule engine parity verification.
- ImportBatchCrashProbe: [ImportBatchCrashProbe/README.md](./ImportBatchCrashProbe/README.md) - Diagnostic child-process test executable that simulates abrupt process crashes across distinct import batch pipeline stages.
- NavPerf: [NavPerf/README.md](./NavPerf/README.md) - Standalone performance harness measuring WPF page navigation latencies, UI dispatch stalls, and SQLCipher/EF Core query costs.
- PdfSpike: [PdfSpike/README.md](./PdfSpike/README.md) - Standalone spike validating QuestPDF Right-to-Left Arabic text shaping, font registration, and PDF/PNG document generation.
- SyntheticDb: [SyntheticDb/README.md](./SyntheticDb/README.md) - Generates deterministic synthetic Electron-schema SQLite databases for importer testing, golden checksum validation, and performance budgets.
