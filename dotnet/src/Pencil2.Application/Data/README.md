# Data

## Overview

Application-level transactional boundary contracts (`Pencil2.Application.Data`).

## Interface

- `[IUnitOfWork.cs:IUnitOfWork]` — `public interface IUnitOfWork` exposing transaction orchestration overloads (`ExecuteAsync`, `ExecuteAsync<T>`).

## Invariants

- `[IUnitOfWork.cs:IUnitOfWork]` — Manages atomic transaction scopes where work delegates execute within a shared boundary; nested invocations join the existing ambient transaction without prematurely committing, and any unhandled exception rolls back the unit of work.

## Side Effects

- `[IUnitOfWork.cs:IUnitOfWork]` — Commits or rolls back transactional database state associated with enclosed delegate operations.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
