# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project state

NotificationDispatcher is an early-stage ASP.NET Core minimal API (.NET 10, nullable + implicit usings enabled) backed by PostgreSQL through EF Core.

Done: the `Notification` domain entity, its persistence, the create / get / list / cancel use cases and their HTTP endpoints, custom exceptions, global error handling, OpenAPI with Scalar (Development only), a fake email sender (registered in every environment), the background worker, the batch processing of pending notifications and the recovery of notifications stuck in `Processing`. Not done yet: authentication and a real email sender.

The solution `NotificationDispatcher.slnx` (XML format) holds two projects:

- `NotificationDispatcher/` — the API.
  - `Domain/` — `Notification` and `NotificationStatus`. State changes go through methods on the entity; setters are private.
  - `Domain/Exceptions/` — `DomainException`, `NotFoundException` and `ConflictException`.
  - `ErrorHandling/` — `GlobalExceptionHandler` and the `AddErrorHandling` / `UseErrorHandling` extensions. `UseErrorHandling` goes first in the pipeline.
  - `Application/` — `NotificationService` (the use cases) and its request/response records. The list is ordered by `CreatedAt` then `Id`, both descending, and is paginated (`page` 1 to 1,000,000, `pageSize` 1 to 100, default 20), with an optional status filter.
  - `Endpoints/` — `NotificationEndpoints`, with the `AddNotificationEndpoints` / `MapNotificationEndpoints` extensions: `POST /notifications` (202 with `Location`), `GET /notifications/{id}`, `GET /notifications` and `POST /notifications/{id}/cancel` (204). Endpoints do not catch exceptions. Statuses travel as text, and responses never include sender, recipient, subject or message. `Program.cs` publishes `/openapi/v1.json` and `/scalar` only in Development. There is no authentication.
  - `Email/` — the `IEmailSender` contract, its request/result types and `FakeEmailSender`, which sends nothing. The recipient picks the scenario: `temporary-error@simulated.test`, `invalid-recipient@simulated.test`, `timeout@simulated.test` (hangs until the token is cancelled) and `fail-then-succeed@simulated.test` (fails the first call for each notification id, remembered in memory); any other address succeeds.
  - `Processing/` — `NotificationWorker` (a `BackgroundService` that decides when each cycle runs), the `INotificationProcessor` contract, `ProcessingResult` / `ProcessingStatus` and the `AddNotificationProcessing` extension, which also registers and validates the options and sets the host shutdown timeout. The worker repeats at once after `Completed`; after `NoWork`, `InfrastructureFailure` or any exception it waits `PollingIntervalSeconds`.
    At the start of each cycle `NotificationProcessor` recovers up to `BatchSize` notifications that have been in `Processing` for `ProcessingTimeoutMinutes` or longer, oldest attempt first: back to `Pending`, due at once (so they can be sent in the same cycle), or to `Failed` when no attempts remain. `LastError` says the result of the previous send is unknown, so a recipient may get an email twice. Each recovery is logged as a warning and is not counted in `ProcessingResult`. A concurrency conflict skips that row; a database failure ends the cycle with `InfrastructureFailure`; on shutdown no more are recovered.
    Then it sends up to `BatchSize` due `Pending` notifications, oldest first, one at a time. It saves the start of the attempt before calling the sender and saves each result before the next one. A send is cut after `SendTimeoutSeconds`. Temporary failures, timeouts and unexpected exceptions are retried after `RetryDelayMinutes` while attempts remain; an invalid recipient fails at once. Only the save of a result is retried (never the send); if the retries run out the batch is suspended and the notification stays in `Processing`. On shutdown it finishes and saves the current send and starts no more. Its logs never include recipient, subject or message.
  - `Persistence/` — `AppDbContext`, Fluent API configurations and migrations.
  - `Options/` — `NotificationProcessingOptions` (section `NotificationProcessing` in `appsettings.json`). Defaults: `BatchSize` 50, `MaxAttempts` 2, `RetryDelayMinutes` 5, `ProcessingTimeoutMinutes` 10, `SendTimeoutSeconds` 30, `PersistenceMaxRetries` 3, `PersistenceRetryDelaySeconds` 5, `ShutdownTimeoutSeconds` 60, `PollingIntervalSeconds` 30. The app does not start if a value is out of range, if `Sender` is not a valid email, or if the shutdown or processing timeout is not longer than `SendTimeoutSeconds + PersistenceMaxRetries * PersistenceRetryDelaySeconds`. `Sender` in `appsettings.json` is a placeholder to replace per environment.
- `NotificationDispatcher.Tests/` — xUnit tests for the domain, the application service (with EF Core InMemory), the exception handler and the endpoints (with `TestServer`), the fake email sender and the worker, processor and their registration (with `FakeTimeProvider`).

## Conventions

- Use cases use `AppDbContext` directly. Do not add repositories, Unit of Work, MediatR or other patterns without asking first.
- Errors: throw `DomainException` for invalid data (400), `NotFoundException` for a missing resource (404) and `ConflictException` when the state, the attempts or the time do not allow the operation (409). Standard exceptions such as `ArgumentException` end up as 500. The handler turns them into `ProblemDetails`; the messages of the three custom ones reach the client, so keep sensitive data out of them.
- Domain rules live in the entity. It takes the current UTC time as a parameter (`utcNow`) and never reads the clock or the configuration.
- The sender is not part of the create request. It comes from `NotificationProcessing:Sender` and is assigned with `AssignSender` before each send attempt (the order of calls is defined in SPEC 04).
- `Notification` uses optimistic concurrency through PostgreSQL's `xmin` system column (shadow property, no extra column). Handle `DbUpdateConcurrencyException` wherever a notification is updated: `CancelNotificationAsync` turns it into `ConflictException`. EF Core InMemory does not reproduce it, so tests force it with a `SaveChangesInterceptor`.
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
