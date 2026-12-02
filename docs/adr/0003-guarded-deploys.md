# 3. Guarded deploys with a live record

Status: accepted (2026-11-26)

## Context
Parallel sessions deployed from their own branches and silently rolled back each other's live work.

## Decision
All deploys go through `deploy/deploy.sh`, `deploy/publish-site-from-mac.sh` or
`deploy/deploy-client.sh`, from the pushed tip of `main` only. Each deploy writes a live record (repo,
commit, time, who, sha256 of every shipped file). The next deploy is refused if it does not contain
the live commit, if a shipped file was changed by hand, or while another deploy holds the server lock.

## Consequences
Rolling back needs an explicit `--force-rollback`. Copying files to the server by hand breaks the next
deploy on purpose. Guard behaviour is covered by `deploy/test-live-guard.sh`.
