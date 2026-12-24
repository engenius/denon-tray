# Agent instructions

## Feature workflow

- Work on one feature or fix per branch.
- Before creating a branch, fetch `origin` and base the branch on the latest `main`.
- Keep each branch focused on the requested change. Avoid unrelated cleanup or formatting.
- Implement the feature and report the result for the user's review. Do not commit or open a pull request while the feature is awaiting review.
- After the user approves the feature as complete, commit the change and open a pull request to `main` in the same step.
- Before committing, inspect the diff and run `git diff --check`.
- When the user gives a new standing requirement, update this file to record it and tell the user you're making that update. No separate approval is needed.

## Build and verification

- Do not build by default. The user has a command that stops the running app, builds it, and launches it. Build only when needed to diagnose or verify an error, or when the user asks.
- Use the default .NET build output folders. Do not create separate output folders for individual builds.
- If a build or test was not run, state that clearly when reporting the change or in the pull request description.

## Project conventions

- DenonTray is a Windows Forms app targeting `net8.0-windows`.
- The receiver can report half-step volume values. Preserve receiver-originated values in the UI unless a feature specifically changes user input behavior.
- Preserve the existing receiver connection and live-update behavior when changing volume controls.
