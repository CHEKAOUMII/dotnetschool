# Pencil2 Source Architecture (src)

## Overview
Core implementation of the Pencil2 Moroccan school management desktop application, structured following clean architecture principles across five distinct C# projects targeting .NET 10.

## Subdirectories & Boundaries
- [Pencil2.Domain](./Pencil2.Domain/README.md) - Core domain entities, business invariants, calendar calculations, stage rules, and lookup normalization.
- [Pencil2.Application](./Pencil2.Application/README.md) - Application use cases, security and session guards, transactional units of work, student/staff registers, timetable workspaces, exam schedules, and import orchestration.
- [Pencil2.Infrastructure](./Pencil2.Infrastructure/README.md) - Encrypted persistence (SQLCipher, EF Core), database migrations, audit logging, backups, and external file readers.
- [Pencil2.UI](./Pencil2.UI/README.md) - Reusable RTL-aware WPF custom controls, converters, theme dictionaries, design tokens, and icon mappings.
- [Pencil2.App](./Pencil2.App/README.md) - Desktop application shell, MVVM page view-models, navigation routing, application bootstrapping, single-instance lifecycle, and printing services.
