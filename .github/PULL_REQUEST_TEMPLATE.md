## What this changes

<!-- The problem first, then the fix. Somebody reading this in two years has
     the code in front of them and no memory of the discussion. -->

## How it was checked

<!-- Commands and their results, not adjectives. -->

- [ ] `dotnet build Hospital.slnx -c Release` — 0 warnings, 0 errors
- [ ] `dotnet run --project tests/Hospital.Tests -c Release` — passed
- [ ] The node was **started** and the change exercised (required for anything
      touching the console, the module wiring or a manifest — a green suite
      says nothing about the boot pipeline)
- [ ] `installer/windows` compiles, if it was touched

## What was NOT checked

<!-- Required. "Nothing" is a valid answer; silence is not. A pull request that
     names its unproven parts is easy to review. One that implies everything was
     tested is not. -->

## Data

- [ ] No `*.sqlite`, `.env`, sync key or real patient data is in this diff
