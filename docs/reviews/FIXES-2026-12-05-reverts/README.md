# The fixes reverted by hand

For [FIXES-2026-12-05.md](../FIXES-2026-12-05.md), "Each fix, reverted in its own build". A plain revert of these fixes
does not build: their tests call what the fix added, or a later fix uses it. Each patch takes the fix's behaviour out
and keeps what they call. In a worktree of the branch, apply one with `git apply <patch>`, build, and run the fix's
tests.

| Patch | Fix | What it does |
|---|---|---|
| `ms1-reading.patch` | `77beaf16`, medication-safety-1's dose reader | Main's reader back in `ParseDose` and the strength and frequency readers. The per-kilogram reader of `462141af` keeps the three helpers it uses. |
| `ms1-perkg.patch` | `462141af`, medication-safety-1's dose per kilogram | The dose check is given no weight. Its tests call `ParseDosePerKg`, so a revert of the reader does not build. |
| `ms6.patch` | `4bff9a30`, medication-safety-6 | `Record` keeps the parameters its tests pass (the ward's grace period, the order's time) and applies main's rule: an hour before the round, and no check of the order's time. |

medication-safety-3 (`63e227d5`) needs no patch. Reverse the commit but for its new `DoseInterval.cs`, which
`DoseIntervalTests` calls:

```
git show 63e227d5 -- src ':!*DoseInterval.cs' | git apply -R --3way
```

On the merged code (after main's PR #451), first put back the revision numbers that `8d062878` changed in its files'
comments, or the revert stops on them:

```
git show 8d062878 -- $(git show --name-only --format= 63e227d5 -- src ':!*.test.ts' ':!*.test.tsx') | git apply -R --index
```
