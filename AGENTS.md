# Mandatory Priority Rules for PhotoReview Application

## Maintain Work Status for the Next AI

- Maintain `task_on_progress.md` at the repository root. Read it upon starting; update it after substantial changes and prior to handoff.
- Keep entries concise: objectives, files reviewed/modified, changes made, roadblocks, remaining tasks, notes for continuation, and test/validation results. Include the update date; never assume unverified claims as facts.
- **Update it again at every one of these triggers, not just once per task** — a doc that says "not yet merged" after it *was* merged is worse than no doc:
  1. **A branch/PR you documented as open gets merged or closed.** Check proactively — `git fetch` before writing "not yet merged"/"in progress"; if status changes later (via `git log`, the user saying "đã merge", CI, etc.), update the doc that same turn, unprompted.
  2. **You push a commit/branch/PR that supersedes or fixes something already in the doc** (e.g. a post-merge fix) — fold it into the existing entry, don't leave the old one standing alone.
  3. **A deferred/blocked item gets unblocked or explicitly declined by the user** — move it out of "deferred" instead of leaving stale reasoning behind.
  4. **Before ending a turn where you pushed anything** — ask: "if someone reads only this file next session, will they know the *current* merge/branch state?"

## Mandatory Process Before Making Changes

The application must prioritize the following principles when processing and reviewing photos:

1. **Minimize Disk Reads:** Always minimize disk I/O as much as possible. Prioritize reusing read data, caching, and efficient sequential reading mechanisms to avoid redundant disk I/O.
2. **Maximize RAM Utilization:** Prioritize using high RAM amounts to optimize speed. The system has 32 GB of RAM, so the target usage is at least 16 GB where applicable. If the total size of the photo folder is under 16 GB, prioritize loading the entire folder into RAM, provided it does not cause errors or severely impact the system.
3. **Prioritize Review Speed:** All designs and optimizations must prioritize the speed of photo switching, image rendering, and fast review operations.

## Documentation Reading Strategy (Token Diet)

**Goal:** Reduce token overhead by tiering documentation. Read only what's needed.

1. **Every session (T0, ≤36 KB total):** `AGENTS.md`, `task_on_progress.md`, `docs/INDEX.md` — establishes context, constraints, and links to scope-specific docs. Also read `AGENTS.local.md` (repo root) if it exists: it is git-ignored, holds this machine's own instructions (build/run steps, local paths) and is not counted in the T0 budget.
2. **Per task (T1, ≤48 KB per file; `docs/architecture.md` ≤64 KB and `OPEN-DECISIONS.md` ≤96 KB, see `tools/docs-budget.ps1`):** Use `INDEX.md` to find which single plan/architecture doc relates to the work. Read that file + relevant ADR. Do not pre-read all plans. `docs/refactoring/decisions/` and `docs/refactoring/perf/`: read only the one fragment file a link in `OPEN-DECISIONS.md`/`PERF-STATUS.md` points you to, never the whole directory.
3. **History (T2):** use `git log --follow -- <path>` or `git show 2f2bf342:<path>` for change rationale and removed evidence; there is no archive directory.
4. **Task completion:** When a task is done and reaches status DONE, compress it to one line in `docs/refactoring/HISTORY.md` and delete the plan/evidence files (git history keeps them); keep `task_on_progress.md` and `docs/ACTIVE-TASKS.md` to open work only — see the "Avoid append-conflicts" rule below for how these two get updated.

## Coding Conventions (Naming & Analyzer Warnings)

**Goal:** Keep the build warning-free without fighting analyzer rules that don't fit the codebase's real conventions.

1. **Production code (`src/`, `tools/`):** Strict PascalCase for all public/internal members. No public mutable fields (`CA1051`) — use properties. New public fields need a documented decision.
2. **Test code (`tests/`):** `Method_Scenario_ExpectedResult` (underscore-separated) is accepted — do not rename tests to remove underscores. `CA1707` is suppressed for test projects via `.editorconfig`, scoped so only test-only methods are exempt.
3. **String comparisons (`CA1310`):** Always pass an explicit `StringComparison`. Use `Ordinal`/`OrdinalIgnoreCase` for file/path names (not culture-aware on Windows); `CurrentCulture` is reserved for user-facing text sorting/display only.
4. **Culture-sensitive formatting (`CA1305`):** Any `ToString`/`Parse`/`Format` writing to a log, CSV, journal, or other machine-read/diagnostic file must use `CultureInfo.InvariantCulture`, never the user's locale (app ships Vietnamese UI text). UI-facing display text may use `CurrentCulture`.
5. **Nullable warnings (`CS8603` and similar):** Fix these for real — they flag a genuine possible-null-return path, not style. Do not suppress.
6. **New analyzer suppressions:** Any new `#pragma warning disable` or `.editorconfig` rule change needs a one-line justification (architecture decision, false positive, etc.) — never suppress silently to make CI green. Release build treats warnings as errors (AR12b).

## Language Convention

1. **English** for code comments, commit messages, PR titles/descriptions, release notes (`release.yml`), and all scripts under `tools/` and `deploy/` (ASCII-only, see BOM rule).
2. **Vietnamese with full diacritics** only for decision fragments in `docs/refactoring/decisions/` and for chat with the user. Never write Vietnamese without diacritics.
3. User-facing app UI text stays Vietnamese. Existing Vietnamese comments are not rewritten in bulk; translate a comment only when you are already editing that line.

## Mandatory Build, Publish, and Git Push Workflow

- After each completed change: commit, and push to an appropriate branch for me to review and merge.
- Version is automatic (`Directory.Build.targets`): `2.0.N`, +1 per merge to master, CI tags `v2.0.N`; never hand-edit `<Version>`.
- Base every PR on `master` (no stacked PRs).

## Agent Workflow (applies on every machine)

- **Decision log:** `master` is the only source of truth for the handoff (`task_on_progress.md`), `docs/refactoring/OPEN-DECISIONS.md` and the current `WORK-*` doc — no `develop` branch. At session start `git fetch` and read them on `origin/master`. Feature/fix/docs branches all start from `origin/master`.
- **Avoid append-conflicts:** a decision's/perf full detail goes in a new file under `decisions/`/`perf/`, never inline
  in `OPEN-DECISIONS.md`/`PERF-STATUS.md`. `OPEN-DECISIONS.md`'s table is GENERATED (see its own header) — add your
  `decisions/<ID>.md`, run `tools/generate-open-decisions.ps1`, commit; `PERF-STATUS.md` still gets one bullet by hand.
  `task_on_progress.md`/`docs/ACTIVE-TASKS.md`: routine PRs don't edit these — a docs-sync PR refreshes them; a check-item PR
  says so in its own description instead.
  - So a routine PR touches ZERO of `task_on_progress.md`/`ACTIVE-TASKS.md`/`OPEN-DECISIONS.md`/`PERF-STATUS.md` beyond its own new
    fragment file (+ regenerating `OPEN-DECISIONS.md`) — by construction, can't conflict with another PR's own new file.
- **Worktrees:** the user runs several sessions on one repo — never switch branches or leave edits in the main checkout; work in `git worktree add .claude/worktrees/<name> -b <branch> origin/master`. Never use bare `git stash` (shared stack). This covers every file (CI/docs/tools too): never edit, commit or pull in the master checkout. If you find edits there, save `git diff` to a patch, `git checkout -- <file>`, and re-apply in a worktree. **Exception:** `git fetch` + `git merge --ff-only origin/master` in the main checkout is allowed, only to sync it before the local Release build `CLAUDE.local.md` asks for. `--ff-only` cannot create a commit, touch a file, or conflict with anything — it only advances the branch pointer, and refuses outright if the checkout is not a clean ancestor of `origin/master`. Never use this to justify a real merge, a rebase, or any command that writes a commit or a file in the main checkout.
- **Parallel agents:** split independent work across subagents in isolated worktrees with a fixed contract (names, files, keys) agreed first; new members/i18n keys are appended at the end of shared files; the lead merges the branches (one integration PR when branches overlap). Pick the cheapest suitable agent/model: `Explore` for read-only searches, a small model for mechanical edits and doc updates, the strongest model only for risky work (concurrency, data safety, Fit/T89, integration merges).
- **No hung agents:** briefing or being a subagent, read `docs/AGENT-HYGIENE.md`: bound every command (timeouts), stop only
  processes you started, use a private scratchpad prefix, and end with `tools/agent-finish-check.ps1 -Worktree <path>` (must
  print `[PASS]`) before the final report - a leftover background process makes a finished agent look running for hours.
  PR flow (auto-fix / auto-merge): `docs/AGENT-HYGIENE.md` section 5 (green-only auto-merge, merge not rebase, `tools/sync-pr-branch.sh`).
- **Verify claims:** never report an agent's "done / N tests pass" without rebuilding (`dotnet build PhotoReview.slnx -c Release`, 0 warnings) and rerunning the gate on the merged result.
- **No stacked PRs:** after the user merges, check each PR head with `git merge-base --is-ancestor <head> origin/master`, not the MERGED label.
- **Recycle Bin:** never run code that deletes from, sweeps or empties the user's real Recycle Bin — including mutation checks of such code (2026-09-24 incident, Q-R9 declined). Use fakes; Native bin tests only remove their own items.
- **Real-machine checks:** Claude runs perf/headless checks on the user's PC itself (machine-specific fixture paths live in `work/diag/fixtures.local.json`); only visual checks go to the user.
- **Asking the user to decide:** never ask a bare question. For every decision give (1) the current state and why it matters, (2) 2-4 options, each with detailed pros and cons (risk to user data, effort, behaviour change, what must be tested/changed), (3) one recommended option with the reason, and (4) what you will do once the user picks. Reply in Vietnamese (user rule). Record the outcome in `OPEN-DECISIONS.md`.

## Tests

- Must fail when the guarded code is broken (mutate to check). No source-text tests, fixed-delay asserts or `Task.Yield()` polling; real-OS tests are `Native`/`Slow` and self-cleaning. Local filter: `Category!=Manual&Category!=Native&Category!=Slow`.
- **Hang guard:** always bound test runs (`test.runsettings`/`verify-all.ps1`); never run `dotnet test` unbounded.
- **No windows on the owner's screen (2026-12-09):** never run raw `dotnet test` on the interactive desktop: a `Category=UI` test opens real windows, steals focus and gets in the way of the person using the PC. Every local run goes through `tools/run-tests-hidden.ps1 <dotnet-test-args>` (private hidden desktop) or `tools/verify-all.ps1 -Hidden`; a subagent brief must say so. Never exclude `Category=UI` to dodge this.
- **Run less, not more:** while developing, run only the test classes you touched (`--filter "FullyQualifiedName~Class"`) plus `Architecture.Tests`; a whole test project or `verify-all.ps1` once at the end, one run at a time per worktree (several agents running suites at once saturate the CPU). CI runs the full set; do not change its filters.
- **Few GUI tests (owner rule 2026-12-09):** GUI/E2E/window/pixel tests are slow, flaky under load and rarely find real bugs. Do not add one when the behaviour can be proved at model/controller/presenter/decoder level; a new one needs a one-line reason in the PR.
- Details: [docs/TESTING.md](docs/TESTING.md)

## Clean up every process a test or script starts

- Whatever a test or script starts (headless browser, dev server, helper) is stopped on every path: pass, fail, timeout, Ctrl+C, and a hard kill of the runner (a detached watcher or a job object).
- Do not trust the spawned PID. Edge and Chrome relaunch themselves and the first process exits at once, so a tree kill of that PID finds nothing. Give each launch a unique `--user-data-dir`, stop every process whose command line holds that name, then delete the profile.
- After a test run, check that nothing it started is left (search command lines for the run's temp prefix) and report leftovers. Stop only processes you started.
