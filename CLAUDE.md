# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project state

NotificationDispatcher is an early-stage ASP.NET Core minimal API (.NET 10, `Microsoft.NET.Sdk.Web`, nullable + implicit usings enabled). `NotificationDispatcher/Program.cs` is still the default weather-forecast template (`/weatherforecast`); no dispatcher logic exists yet. The README is just a title. There are no tests and no test project.

The solution file is `NotificationDispatcher.slnx` (new XML solution format) at the repo root; the single project lives in `NotificationDispatcher/`.

## Commands

Run from the repo root:

```
dotnet build NotificationDispatcher.slnx
dotnet run --project NotificationDispatcher --launch-profile http    # http://localhost:5104
dotnet run --project NotificationDispatcher --launch-profile https   # https://localhost:7299 (+ http 5104)
```

`NotificationDispatcher/NotificationDispatcher.http` holds sample requests for use with the Visual Studio / Rider HTTP client.

## Spec-driven workflow

The repo has two project skills (mirrored in `.claude/skills/` and `.agents/skills/`, tracked by `skills-lock.json`):

- `/spec <feature>` — interactive spec designer; asks clarifying questions, then writes a numbered spec into `specs/` (folder is created on first use). It reads CLAUDE.md/README for context and matches the language and conventions of existing specs. It writes no code.
- `/spec-impl <NN-spec-name>` — implements an *Approved* spec: creates a git branch named after the spec and works step by step, pausing for diff review. Optional config in `specs/.spec-config.yml` (`AutoCreateBranch`, `AutoCommitSteps`).

For large features, write a spec with `/spec` before coding.
