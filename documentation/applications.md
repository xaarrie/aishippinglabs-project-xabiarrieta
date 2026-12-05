# Applications and navigation
[Project README](../README.md) · [Español](applications-es.md)

## Choose the application

| Application | Purpose | Database | OpenAI key |
|---|---|---|---|
| Main web application | Maintain project timelines, review facts and ask grounded questions | PostgreSQL + pgvector | Needed for live model operations |
| EvaluationWeb | Compare captured answers, human ratings and model judgments | No | No |
| EvaluationLabeler | Label compatible captured search results Good/Bad | No | No |

The evaluation viewer does not run the agents. The judge runner produces evaluation files separately.

The main application changes project data; the two evaluation tools inspect or label evaluation files instead. Opening a captured answer in a viewer is therefore different from running an agent to produce a new answer.

## Main application: prerequisites and configuration

Install the .NET 10 SDK, Node.js/npm compatible with Vite 7, and PostgreSQL with pgvector. The [target framework](../dotnet/Directory.Build.props), [frontend dependencies](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/package.json), and [database migration guide](../dotnet/src/ProjectTimeline.Database/Migrations/README.md) are the source references.

Configure these variables privately in the launching process:

| Environment variable | Purpose |
|---|---|
| `ConnectionStrings__ProjectTimeline` | PostgreSQL connection for the selected application database |
| `Authentication__SigningKey` | Private signing key for authentication tokens; mandatory |
| `PROJECT_TIMELINE_ADMIN_PASSWORD` | Initial administrator password; needed only when the database has no users |
| `OPENAI_API_KEY` | OpenAI credential for live agent/provider operations |

Never commit real values or put them in screenshots. A repository-root `.env` file is not by itself proof that every .NET executable loads it. Configure the actual process environment. The web application and judge runner are separate processes.

**Startup modifies the database:** the host applies migrations and initializes roles/users before serving requests. Back up the intended database first. Do not point a trial installation at an unrelated database.

The checked-in development launch profile contains local configuration. Use `--no-launch-profile` below to avoid unintentionally overriding your private environment or selecting someone else's database. Configuration and initialization are implemented in [Program.cs](../dotnet/src/ProjectTimeline.UI.WebApi/Program.cs) and [DatabaseSetup.cs](../dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs).

From the repository root:

```sh
npm --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp install
npm --prefix dotnet/src/ProjectTimeline.UI.WebApi/ClientApp run build
dotnet run --project dotnet/src/ProjectTimeline.UI.WebApi -p:SkipClientBuild=true --no-launch-profile -- --urls http://127.0.0.1:5000
```

Open **http://127.0.0.1:5000**. The explicit frontend build is why the launch can skip rebuilding it. These are setup instructions, not a claim of a fresh-machine installation test.

If the database is empty, initialization creates the development administrator using the email defined in `DatabaseSetup.cs` and your initial password. If any user already exists, startup does not recreate or reset that account. A restored database uses its existing accounts.

## Screens and navigation

The authoritative route definitions are in [App.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/App.jsx).

| Screen | Route or location | Purpose |
|---|---|---|
| Sign-in | Unauthenticated application | Establish the user session |
| Password recovery/reset | `/recovery-request`, `/reset-password` | Account recovery |
| Projects | `/projects` (also root after authentication) | Browse accessible projects |
| Project create/edit | `/projects/new`, `/projects/:id/edit` | Maintain project metadata |
| Project workspace | `/projects/:id` | Timeline setup, chronology, search, snapshots and collaborators |
| Project conversation | `/search` | Select authorized context and ask questions |
| Entry creation | `/projects/:projectId/timelines/:timelineId/entries/new` | Save a new source entry |
| Entry detail/edit | Same prefix with `:entryId` or `:entryId/edit` | Read/edit sources, artifacts, extraction and fact review |
| Profile | `/profile` | Account settings |
| Users/create/edit | `/users`, `/users/new`, `/users/:id/edit` | Administrator account management |

Legacy timeline-management URLs resolve to the project workspace. They are not additional independent screens. Unknown routes show not-found; available actions depend on access rights.

```mermaid
flowchart TD
    Login[Sign in] --> Projects[Projects]
    Login --> Recovery[Password recovery and reset]
    Projects --> Workspace[Project workspace]
    Projects --> ProjectEdit[Create or edit project]
    Workspace --> Entry[Entry detail]
    Workspace --> New[New entry]
    New --> Entry
    Entry --> Edit[Edit entry]
    Entry --> Extract[Extraction and clarification]
    Entry --> Review[Fact review]
    Workspace --> Search[Timeline search]
    Search --> Entry
    Projects --> Conversation[Project conversation]
    Projects --> Profile[Profile]
    Projects --> Admin[Users - administrator only]
```

### Where agents participate

- Document composition/upload and extraction are embedded entry workflows, not separate top-level routes: [EntryDocumentUpload.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryDocumentUpload.jsx), [EntryExtractionWizard.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/EntryExtractionWizard.jsx).
- Extraction and independent semantic verification produce grounded candidate information; review and clarification allow corrections. [FactReview.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/FactReview.jsx) displays review operations. Explicit acceptance is distinct from merely generating a proposal.
- [GlobalSearch.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/GlobalSearch.jsx) and [ConversationAnswer.jsx](../dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/src/ConversationAnswer.jsx) expose grounded search/conversation. The model can invoke the read-only search tool; the server enforces access, budgets and evidence validation. This is not unrestricted autonomous execution.
- Account/project CRUD is not itself evidence of an agent call. Live generation, search and embeddings can incur charges. The agent guides describe the backend contracts separately.

## EvaluationWeb: view and annotate judgments

From the repository root:

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationWeb --no-launch-profile -- --root Evaluations/JsonFiles
```

Open **http://127.0.0.1:7733**. Select a directory, then a JSONL file. Existing examples include `agent-judgments-20261114T111753Z/extraction.jsonl` and `verification.jsonl`. These are existing artifacts, not a new evaluation run.

Human cards hold the original captured answer and an initially optional human rating. LLM cards hold the same answer and the model judgment. Rate the Human side, correct the LLM judgment if appropriate, and wait for **Saved**. Original responses are not editable.

The root is a server-local directory, **not a browser file upload**. To ingest new results, generate/copy compatible JSONL under that root, browse to it and open it. Reads create lock sidecars; annotation changes autosave. Work on copies when experimenting.

For a no-key synthetic demonstration, use `--root evals/examples` and open `evaluation-comparison.jsonl`. Its example metrics are fixture behavior, not measured agent quality. Copy the fixture first if you plan to modify ratings.

See [detailed viewer behavior and conflict recovery](../dotnet/docs/evaluation-comparison.md) and [viewer source](../dotnet/src/ProjectTimeline.EvaluationWeb/Program.cs). The viewer binds loopback and is not an internet deployment.

## EvaluationLabeler: a different tool

This older, separate labeling application uses compatible captured search-result JSONL as input and writes a labels CSV:

```sh
dotnet run --project dotnet/src/ProjectTimeline.EvaluationLabeler --no-launch-profile -- --input <compatible-search-results.jsonl> --labels <new-labels.csv>
```

Open **http://127.0.0.1:5198**. It requires neither PostgreSQL nor OpenAI. Confirming labels changes the output CSV; avoid concurrent writers. Do not assume a comparison JSONL file is interchangeable with this tool's input. See [its format and usage guide](../dotnet/src/ProjectTimeline.EvaluationLabeler/README.md).
