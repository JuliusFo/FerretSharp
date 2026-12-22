---
name: deep-review
description: Review one flow of FerretSharp completely, across all layers and regardless of when the code was written (e.g. the write path) – map it, fix its invariants, let parallel read-only agents read the same flow from different angles, write docs/reviews/review-X.Y.Z-<flow>.md and implement the approved findings as an R package.
disable-model-invocation: true
argument-hint: "[flow]"
---
Talk to the user in German. `complete-code-review` goes for breadth and mostly sees what is new; this skill goes for depth: **one** flow, read in full from its entry points to the database and back. The model is `docs/reviews/review-3.75.0-write-path.md` – read it first, also for format and wording.

The flows are in `flows.md` (next to this file): bounds, where to start, invariants, angles.

## 1. Choose the flow

- `$ARGUMENTS` names a flow (its id or its German name in `flows.md`): take it.
- No argument: show the flows with the date of their last deep review (`docs/reviews/README.md`, table "Tiefen-Reviews je Ablauf"), recommend one with a reason (never reviewed, longest ago, many findings since), and **stop** for the choice.
- An unknown flow: draft its section for `flows.md` in the form of the others and show it. Whatever the user has not confirmed is marked "proposal, not confirmed" there.
- Invariants marked as a proposal are shown to the user before any agent starts. **Stop and wait**; then remove the mark or correct them.

## 2. Prepare

As in step 1 of `complete-code-review/SKILL.md` (own branch at `origin/main`, clean tree, snapshot SHA, a detached worktree if this session has none), with this context: the last deep review of the flow, the findings about it in later reviews, its entries in `docs/backlog/`, and the rules and ADRs that `flows.md` names.

## 3. Map

Done in this session, before any agent starts, always anew from the code – never copied from the last review.

- **Core:** the types that carry the flow, one line each, with the states they go through.
- **Entry points:** every way into the flow, numbered, each with its chain of calls to the end (bind, savepoint, session closed …). Search for the callers of the core types instead of relying on `flows.md`: also shortcuts, menus, links, agents, timers, events, crash and exit paths.
- **Files:** the list of files the map touches, with line counts.

Every agent must be able to read all of these files in full. If that is too much for one agent, propose a narrower flow to the user and **stop**.

## 4. Agents by angle

Spawn one `general-purpose` agent per angle in one message, all on the same files. The angles are in `flows.md`; without any there:

| Angle | Question |
|---|---|
| Data | Is every value, row and count right, also at the edges of Oracle's types? |
| State | What happens with two actions at once, a cancel, an error or a partial success, a silent VPN? |
| Guards | Does every way hold the locks, the read-only and Prod rules, redaction? Includes the security pass of the checklist for every outside source of the flow. |
| Tests | Which break of the flow does no test notice? |

All agents only read (no edits, commits, checkout, stash). The exception is the test agent: it gets a detached worktree of its own in the scratchpad, the only place where it builds, runs tests and breaks code. It never touches the snapshot or this session's checkout.

Every prompt contains:
- the snapshot path and SHA, the map with all entry points, and the invariants;
- its angle and what it leaves to which other agent, and `.claude/skills/branch-code-review/checklist.md`;
- "Read every file of the map in full, old code with the same care as new. Go through the entry points one by one and say for each which invariant holds and where it is enforced";
- "Known findings and backlog entries only if their implementation is missing or faulty";
- the answer format of `complete-code-review` step 2, with the id prefix of the angle from `flows.md`; plus every entry point missing from the map.

**The test agent** samples mutations: for every invariant a few breaks at the places that enforce it (remove a check, swap an order, swallow an error). Per break: change, run Core.Tests and UI.Tests, note which test catches it, restore. Integration tests only by reading. A break no test catches is a finding.

Wait for all agents.

## 5. Consolidate, present, implement

Steps 3 to 5 of `complete-code-review/SKILL.md`, with these differences:

- The document is `docs/reviews/review-X.Y.Z-<flow>.md`, titled "Tiefen-Review <Ablauf> X.Y.Z (date)". It also holds the invariants, the mutation table and, as an appendix, the map.
- A finding of severity S or M is not only read but **reproduced or measured** where a test can do it; that test stays in the scratchpad for the R package. Say which ones are only read.
- For every invariant say whether it holds, and which findings break it.
- The R package is named after the flow: protocol `docs/work-packages/r<n>-review-<flow>.md`, branch `wp/r<n>-review-<flow>`.
- `docs/reviews/README.md`: a row in the overview, and the date and link in "Tiefen-Reviews je Ablauf".
- `flows.md`: correct bounds, starting points or invariants that turned out wrong. The map does not go there – it is outdated with the next package.
