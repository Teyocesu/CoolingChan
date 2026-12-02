## What does this change?

<!-- A short description. Mention the issue it fixes, e.g. "Fixes #123". -->

## How was it tested?

- [ ] `dotnet test` passes
- [ ] Added or updated tests for the change
- [ ] Tried it on real hardware (model: ...) or in `--demo` mode

## Safety checklist (fan control changes)

- [ ] Fans still return to Auto on exit and on sensor loss
- [ ] MAX still triggers at the limits, also in Manual
- [ ] Fans never go below the personality's floor
