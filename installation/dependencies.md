# Reproducible dependencies

[Español](dependencies-es.md) · [Container build](containers.md)

The repository selects .NET SDK **10.0.404** exactly in `global.json`; install that SDK before running `dotnet` from the repository. Roll-forward is disabled. `dotnet/Directory.Build.props` enables NuGet lockfile generation for the solution. The frontend has its own `package-lock.json`; use `npm ci`, not `npm install`, for a clean, lockfile-based installation.

A lockfile records the resolved dependency graph so a later restore can check it against that record. It does not contain every package or prove the application runs: package availability and runtime verification are separate concerns.

## Generate and verify NuGet locks

From the repository root, with access to the configured package sources:

```sh
dotnet restore dotnet/ProjectTimeline.sln --use-lock-file
dotnet restore dotnet/ProjectTimeline.sln --locked-mode
```

The first command generates or updates the project `packages.lock.json` files; review and commit those files with any intentional dependency change. It may resolve packages and is not itself a locked verification. The second rejects a dependency graph that differs from the locks. Until both commands succeed and the resulting locks are checked in, NuGet reproducibility is not verified. For subsequent builds/tests use a successful locked restore first and `--no-restore` to avoid an implicit unlocked restore. These commands do not establish an offline restore: the SDK and packages must already be available for an offline run.

## Isolation and container limits

Use a clean checkout and isolated package caches when checking reproducibility; do not copy local configuration, credentials, `bin`, `obj`, or `node_modules` into a container build. The Docker build uses a separate Node stage with `npm ci`; its SDK stage needs the root `global.json`, lockfiles and a compatible SDK, and must explicitly restore in locked mode before publishing without another restore. The Dockerfile now copies these inputs and explicitly performs locked restores before no-restore publishing/building. All fourteen project locks were generated and the solution locked restore passed locally. The container guide describes the separately observed image execution and its limits.

Image tags such as `node:22-bookworm-slim` and `mcr.microsoft.com/dotnet/sdk:10.0.404` are mutable, as are runtime and database tags. A tag can change underlying OS packages or SDK versions, including becoming incompatible with the exact SDK pin. Pin and maintain image digests for stronger isolation; neither lockfiles nor the current tags guarantee byte-identical images. Container builds and runtime behavior require separate validation on a container-capable host.
