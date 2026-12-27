# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project state

NotificationDispatcher is an early-stage ASP.NET Core minimal API (.NET 10, nullable + implicit usings enabled) backed by PostgreSQL through EF Core.

Done: the `Notification` domain entity, its persistence, the create / get / cancel use cases, custom exceptions, global error handling, a fake email sender (registered in every environment; nothing calls it yet) and the background worker with a provisional processor. Not done yet: HTTP endpoints for those use cases, the real notification processing (sending and status changes) and a real email sender. `Program.cs` still exposes only the template `/weatherforecast` endpoint.

The solution `NotificationDispatcher.slnx` (XML format) holds two projects:

- `NotificationDispatcher/` — the API.
  - `Domain/` — `Notification` and `NotificationStatus`. State changes go through methods on the entity; setters are private.
  - `Domain/Exceptions/` — `DomainException`, `NotFoundException` and `ConflictException`.
  - `ErrorHandling/` — `GlobalExceptionHandler` and the `AddErrorHandling` / `UseErrorHandling` extensions. `UseErrorHandling` goes first in the pipeline.
  - `Application/` — `NotificationService` (the use cases) and its request/response records.
  - `Email/` — the `IEmailSender` contract, its request/result types and `FakeEmailSender`, which sends nothing. The recipient picks the scenario: `temporary-error@simulated.test`, `invalid-recipient@simulated.test`, `timeout@simulated.test` (hangs until the token is cancelled) and `fail-then-succeed@simulated.test` (fails the first call for each notification id, remembered in memory); any other address succeeds.
  - `Processing/` — `NotificationWorker` (a `BackgroundService` that decides when each cycle runs), the `INotificationProcessor` contract and the `AddNotificationProcessing` extension, which also registers the options. `ProcessPendingAsync` returns `true` only if it processed something: the worker then repeats at once; otherwise, or after any exception, it waits `PollingIntervalSeconds`. `NotificationProcessor` is provisional: it only logs that there are pending notifications, changes nothing and returns `false`.
  - `Persistence/` — `AppDbContext`, Fluent API configurations and migrations.
  - `Options/` — `NotificationProcessingOptions` (section `NotificationProcessing` in `appsettings.json`). `PollingIntervalSeconds` (default 30) must be between 1 and 3600 or the app does not start.
- `NotificationDispatcher.Tests/` — xUnit tests for the domain, the application service (with EF Core InMemory), the exception handler (with `TestServer`), the fake email sender and the worker, processor and their registration (with `FakeTimeProvider`).

## Conventions

- Use cases use `AppDbContext` directly. Do not add repositories, Unit of Work, MediatR or other patterns without asking first.
- Errors: throw `DomainException` for invalid data (400), `NotFoundException` for a missing resource (404) and `ConflictException` when the state, the attempts or the time do not allow the operation (409). Standard exceptions such as `ArgumentException` end up as 500. The handler turns them into `ProblemDetails`; the messages of the three custom ones reach the client, so keep sensitive data out of them.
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
