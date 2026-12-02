# 2. Issues, pull requests and a protected main

Status: accepted (2026-12-02)

## Context
Many agent sessions worked in parallel and merged straight into `main`; deploys from different
branches rolled each other back, and knowledge lived in chat histories.

## Decision
- Every change starts from an issue on the "Dare" project and lands through a pull request.
- `main` is protected: pull request required, CI (`ci`) and the `claude-review` status required, branch
  up to date, squash merge only, no force push or deletion.
- Each task gets its own worktree and branch `t/<issue>-<slug>`; a shared claim registry on the
  development machine stops two sessions taking the same task and limits concurrent workers.
- Merging never deploys; releases are a separate, explicitly approved step.

## Consequences
One commit per change on `main`, traceable to an issue. Direct pushes to `main` are refused by GitHub.
Review is recorded as a commit status because a single account cannot approve its own pull requests.
