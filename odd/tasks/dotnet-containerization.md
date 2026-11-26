# Containerize the .NET application

Implement IMP-02 from eval.md; preserve unrelated local edits. Container proof is required before checking the backlog item.
Delivery: ask-on-risk; forecast below400 authored changed lines. Risk: items2/5 (image privacy and runtime environment).

## Specs

S1: "continua con las tareas pendientes"
Scope: next runnable item IMP-02 in eval.md: multistage React/ASP.NET build and pgvector-compatible external PostgreSQL. Compose and automated seed orchestration remain IMP-03; no paid evaluations or installation of host software.

## Tasks

T1 | S1 | inline | done | commit: pending | Add multistage image, minimal build context, offline checks and bilingual usage notes; exclude credential-bearing config.
T2 | S1 | independent verification | blocked | commit: pending | Review image boundaries and check available evidence; actual build/run requires container tooling.

## Log

L1: continua con las tareas pendientes
L3: User selected "Preparar archivos y validar después". Static review mwxbi01v-r-7t1n found no blockers. Local structural checks passed (stage count/order, declared nonroot user, exclusions, bilingual links); no meaningful executable RED without Docker, and no image/runtime claim. T2 waits for a container-capable host. IMP-02 remains unchecked.
L2: main6a4aabc -> feat/dotnet-containerization. Docker and Podman commands unavailable(exit127). Do not install host software without specific authorization; offline checks are not container proof. API appsettings contains a credential-bearing value: exclude all appsettings from context and inject settings only at runtime. Native conversion uses managed PDF/ZIP/XML paths; Linux conversion unverified.
