---
name: ship-wp
description: Implement a work package from the roadmap end to end, from plan to green CI
disable-model-invocation: true
---
1. Read the WP's file in `docs/work-packages/` (listed in `docs/roadmap.md`) and write the plan. Wait for approval.
2. Implement core, UI, tests and docs. The planning file becomes the protocol; move its line from the roadmap to the index (`docs/work-packages/README.md`, one short line; details and class names go into the protocol). In `docs/backlog/` remove what the package has done (single points too) and add what it leaves open to the file of its area, as „Fortsetzung von WP-NN“. `DocsTests` checks index, roadmap and links.
3. Run E2E in a scratch instance (`docs/e2e-testing.md`): CDP for state, real Windows clicks via `tools/e2e/Invoke-RealClick.ps1` for mouse interactions. Run `tools/e2e/Test-InjectedInput.ps1` first; if a driver (an anti-cheat one) filters injected input, ask the user to click and read the effect via CDP.
4. Run `pwsh -NoProfile -File tools/linux/Test-Linux.ps1` (build and unit tests under Linux, like the CI's first job) and fix what fails there.
5. Push, open the PR and enable auto-fix.
6. Run `/branch-code-review` (separate agent, findings by severity, wait for approval, fix, second pass).
7. Push and watch CI to green.
8. Remove the test DB container this session created, by its name (`docker rm -f <name>`) – never `ferret-sample` or another session's container. Ask first if more E2E may follow.
