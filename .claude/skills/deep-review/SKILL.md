---
name: deep-review
description: Review one flow of FerretSharp completely, across all layers and regardless of when the code was written (e.g. the write path) – map it, fix its invariants, let parallel read-only agents read the same flow from different angles, write docs/reviews/review-X.Y.Z-<flow>.md and implement the approved findings as an R package; with "auto" without asking, until the PR is open.
disable-model-invocation: true
argument-hint: "[auto] [flow]"
---
Talk to the user in German. `complete-code-review` goes for breadth and mostly sees what is new; this skill goes for depth: **one** flow, read in full from its entry points to the database and back. The model is `docs/reviews/review-3.75.0-write-path.md` – read it first, also for format and wording.

**Auto mode:** if the arguments begin with `auto`, read `.claude/skills/branch-code-review/auto.md` first. It replaces every place below, and in the steps taken from `complete-code-review`, that stops, asks or waits, and ends with the open PR. The flow is what follows `auto`.

The flows are in `flows.md` (next to this file): bounds, where to start, invariants, angles.

## 1. Choose the flow

- No argument: show the flows with the date of their last deep review (`docs/reviews/README.md`, table "Tiefen-Reviews je Ablauf"), recommend one with a reason (never reviewed, longest ago, many findings since), and **stop** for the choice.
- With a flow, check the branch before anything else, as in step 1 of `complete-code-review/SKILL.md`: own branch, at `origin/main`, clean tree. Otherwise refuse or ask as described there.
- `$ARGUMENTS` names a flow (its id or its German name in `flows.md`): take it. It is close to a known name: ask which one is meant.
- An unknown flow: draft its section for `flows.md` in the form of the others, under a short English id (only `a-z` and `-`; it ends up in file and branch names).
- If `flows.md` gives a size above the guide in step 3, ask here whether to split the flow, before anything is confirmed.
- Whatever `flows.md` marks as "proposal, not confirmed" for this flow – a new section entirely – is shown to the user in German before any agent starts: bounds, invariants, angles. **Stop and wait**, then correct it, remove the mark and commit `flows.md` alone (`docs: confirm the review flow <flow>`).

## 2. Prepare

The snapshot is taken now, after that commit, as in step 1 of `complete-code-review/SKILL.md` (SHA, version, a detached worktree if this session has none), with this context instead of the one there: the last deep review of the flow, the findings about it in later reviews, its entries in `docs/backlog/`, and the rules and ADRs that `flows.md` names.

## 3. Map

Done in this session, before any agent starts, always anew from the code – never copied from the last review.

- **Core:** the types that carry the flow, one line each, with the states they go through.
- **Entry points:** every way into the flow, numbered, each with its chain of calls to the end (bind, savepoint, session closed …). Search for the callers of the core types instead of relying on `flows.md`: also shortcuts, menus, links, agents, timers, events, crash and exit paths.
- **Files:** the files the map touches, with line counts. For a large shared file (`ShellState`, `OracleSession`) the map names the members that belong to the flow; only those are read in full.

Every agent must be able to read all of that. Guide: about 10,000 lines (proposal, not confirmed). Above it, propose a narrower flow to the user and **stop**. A narrower flow gets its own section and id in `flows.md` and its own row in "Tiefen-Reviews je Ablauf": back to the confirmation and commit in step 1, then a new snapshot.

## 4. Agents by angle

Spawn one `general-purpose` agent per angle in one message, all on the same files. `flows.md` names the angles of the flow and their id prefixes; the questions are always these:

| Angle | Question |
|---|---|
| Data | Is every value, row and count right, also at the edges of Oracle's types? |
| State | What happens with two actions at once, a cancel, an error or a partial success, a silent VPN? |
| Guards | Does every way hold the locks, the read-only and Prod rules, redaction? |
| Tests | Which break of the flow does no test notice? |

A flow may replace an angle by one of its own (`flows.md` says which question it answers). The guards angle **always** does the security pass of the checklist, for every outside source of the flow, not only for those `flows.md` names.

Every prompt contains:
- the rules: read only – no edits, commits, checkout or stash, no build, no test run, no further agents. Only the test agent may do more, and only as described below;
- the snapshot path and SHA, the map with all entry points, and the invariants;
- its angle and what it leaves to which other agent, and `.claude/skills/branch-code-review/checklist.md`;
- "Read everything the map lists in full, old code with the same care as new. Go through the entry points one by one and say for each which invariant holds and where it is enforced. Name at the end what you did not read";
- "Known findings and backlog entries only if their implementation is missing or faulty";
- the answer format of `complete-code-review` step 2, plus every entry point missing from the map.

**The test agent** gets three to four detached worktrees of its own in the scratchpad (fewer on a machine with less than 16 cores or 32 GB), the only places where it builds, runs tests and breaks code; it never touches the snapshot or this session's checkout. It samples mutations: for every invariant a few breaks at the places that enforce it (remove a check, swap an order, swallow an error).
- Per break: change, build both test projects one after the other, then run Core.Tests and UI.Tests at the same time with `--no-build` (four worktrees: 58 breaks in 17 minutes, review 3.83.0-schema-compare-audit), note which test catches it, restore. A build that cannot write a DLL: look for a `FakeModelHost` left behind by that worktree and end only that one. `git diff --exit-code` must be clean before the next break, otherwise the next result counts two.
- The worktrees work side by side, each on its own share of the breaks and with one break at a time (one worktree took 1 h 45 min for 143 runs and used 5 to 30 % of 24 cores, review 3.83.0-read-path). A fresh worktree needs `dotnet restore src/FerretSharp.App` once, or `ThirdPartyNoticesTests` fails. First the unbroken code in all of them at once: a test that fails there is flaky under load and does not count.
- A break caught only by a test with a time limit or a file lock runs once more alone, with nothing beside it: under load such a test fails without the break.
- Every run has a time limit (`--hangdump --hangdump-timeout 5m`, as in the CI, and a limit on the command). A run that hangs counts as caught ("hängt").
- Never break `SafeDelete`, a path check before deleting or writing, anything that starts a process, or the Windows Credential Manager store in the App project. Read their tests instead.
- Integration tests only by reading. A break no test catches is a finding.

Wait for all agents.

## 5. Consolidate, present, implement

Steps 3 to 5 of `complete-code-review/SKILL.md`, with these differences:

- A finding of severity S or M is not only read but **reproduced or measured** where a test can do it – in one of the test agent's worktrees, once that agent is done and `git status` is clean there. Copy the test files to the scratchpad outside the worktree, they go into the R package. Say which findings are only read.
- Measure against Oracle only in a container of your own, by name (`docs/e2e-testing.md`), and remove it afterwards. Never `ferret-sample`, never a connection of the user.
- Then remove the worktrees you created, each by its exact path in the scratchpad: `git worktree remove --force <path>`. If that fails, name the folder to the user; no recursive delete.
- The document is `docs/reviews/review-X.Y.Z-<flow>.md`, titled "Tiefen-Review <Ablauf> X.Y.Z (date)". It also holds the invariants, the mutation table and, as an appendix, the map.
- For every invariant say whether it holds, and which findings break it.
- The R package is named after the flow: protocol `docs/work-packages/r<n>-review-<flow>.md`, branch `wp/r<n>-review-<flow>`.
- `docs/reviews/README.md`: a row in the overview, and the date and link in "Tiefen-Reviews je Ablauf".
- `flows.md`: correct bounds, starting points or invariants that turned out wrong; changed invariants again need the user's confirmation. The map does not go there – it is outdated with the next package.
