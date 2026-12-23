---
paths:
  - "**/Dockerfile*"
  - "**/*.csproj"
  - "Directory.*.props"
  - "Directory.*.targets"
  - "nuget.config"
  - ".globalconfig"
  - "LotroKoniecDev.slnx"
  - ".dockerignore"
  - "global.json"
  - ".config/dotnet-tools.json"
  - ".github/dependabot.yml"
  - ".github/workflows/**"
  - "scripts/**/check-dockerfile-restore-graph*"
---

# Docker restore layers and the .NET version — detail

The rules are in the root `CLAUDE.md` → "Docker restore layers are loud and gated" (ADR-0028) and
"A .NET major moves only in a PR of our own".

## Docker restore layers (ADR-0028, amended)

`dotnet restore` skips a missing project file and still **exits 0**, so a Dockerfile that lists
`.csproj` files must COPY the **full transitive closure** of the projects it restores. Two
defences: image builds run `dotnet build`/`publish` with **`--no-restore`**, which turns the gap
into `NETSDK1004`; and `scripts/check-dockerfile-restore-graph.sh` (+ `.ps1` twin) runs in **both**
`pr-verify` and `ci`. The image job fires only on Dockerfile/workflow edits, never on the
project-graph changes that stale a COPY list, so the guard is the one that catches those.

**The Blazor exception (#414):** the frontend image's `dotnet build` runs **without**
`--no-restore`, because `blazor.web.js` comes from a package the SDK references only once it sees
`.razor` files, never in the `.csproj`-only restore; with the flag every `_framework/*` asset 404s
at runtime. `publish` keeps the flag.

**The app images copy only `src/`, never `COPY . .` (#1793):** a copy of the repo root sends every
local file that `.dockerignore` does not name, such as the `intel/` folder, and every change in docs or
tests then builds the apps again. A new root file that the build reads, such as
`Directory.Build.targets`, `nuget.config` or `global.json`, joins the root `COPY` lines of every
Dockerfile, because the image build ignores a missing one with no message.

## The .NET major (#1444)

The repo stays on .NET 10, an LTS release. .NET 11 is a short-term release whose support ends in
November 2028, the same month as .NET 10's, so moving buys no support time. The .NET 11 sdk and
aspnet images cannot run our .NET 10 apps, `dotnet ef` or the tests, and some .NET 11 packages break
our build (#1446).

- `.github/dependabot.yml` ignores major updates of the `dotnet/*` images and of the NuGet packages
  whose major follows .NET's; its comments say what that holds back.
- A PR that adds a package checks it against that list: a package whose major follows .NET's must
  be covered, and no pattern may catch a package with its own version line, or its major updates
  stop and nothing shows it.
- The move is one PR that changes the target frameworks, the images, the SDK version CI installs,
  those packages and every `dependabot.yml` entry that waits for the move.
