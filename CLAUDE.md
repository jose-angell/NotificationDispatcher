# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project state

NotificationDispatcher is an early-stage ASP.NET Core minimal API (.NET 10, nullable + implicit usings enabled) backed by PostgreSQL through EF Core.

Done: the `Notification` domain entity, its persistence and the create / get / cancel use cases. Not done yet: HTTP endpoints for those use cases, the sending worker, custom exceptions and a global exception handler. `Program.cs` still exposes only the template `/weatherforecast` endpoint.

The solution `NotificationDispatcher.slnx` (XML format) holds two projects:

- `NotificationDispatcher/` — the API.
  - `Domain/` — `Notification` and `NotificationStatus`. State changes go through methods on the entity; setters are private.
  - `Application/` — `NotificationService` (the use cases) and its request/response records.
  - `Persistence/` — `AppDbContext`, Fluent API configurations and migrations.
  - `Options/` — `NotificationProcessingOptions` (section `NotificationProcessing` in `appsettings.json`).
- `NotificationDispatcher.Tests/` — xUnit tests for the domain and the application service (the latter with EF Core InMemory).

## Conventions

- Use cases use `AppDbContext` directly. Do not add repositories, Unit of Work, MediatR or other patterns without asking first.
- Domain rules live in the entity. It takes the current UTC time as a parameter (`utcNow`) and never reads the clock or the configuration.
- The sender is not part of the create request. It comes from `NotificationProcessing:Sender` and is assigned with `AssignSender` before each send attempt (the order of calls is defined in SPEC 04).
- EF mapping goes in `IEntityTypeConfiguration` classes with explicit snake_case names, no data annotations.
- Code identifiers are in English; specs, README and code comments are in Spanish.

## Commands

Run from the repo root:

```
docker compose up -d                                                # PostgreSQL (copy .env.example to .env first)
dotnet build NotificationDispatcher.slnx
dotnet test NotificationDispatcher.slnx                             # no database needed
dotnet run --project NotificationDispatcher --launch-profile http   # http://localhost:5104
dotnet run --project NotificationDispatcher --launch-profile https  # https://localhost:7299 (+ http 5104)
```

Migrations are applied manually, never at startup:

```
dotnet tool restore
dotnet ef database update --project NotificationDispatcher
dotnet ef migrations add <Name> --project NotificationDispatcher --output-dir Persistence/Migrations
```

`NotificationDispatcher/NotificationDispatcher.http` holds sample requests for the Visual Studio / Rider HTTP client.

## Spec-driven workflow

The repo has two project skills (mirrored in `.claude/skills/` and `.agents/skills/`, tracked by `skills-lock.json`):

- `/spec <feature>` — interactive spec designer; asks clarifying questions, then writes a numbered spec into `specs/`. It reads CLAUDE.md/README for context and matches the language and conventions of existing specs. It writes no code.
- `/spec-impl <NN-spec-name>` — implements an *Approved* spec: creates a git branch named after the spec and works step by step, pausing for diff review. Optional config in `specs/.spec-config.yml` (`AutoCreateBranch`, `AutoCommitSteps`).

For large features, write a spec with `/spec` before coding.
