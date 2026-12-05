# Peer review documentation

Sequential, source-verified bilingual documentation for reviewers unfamiliar with the project.
Preserve existing unrelated changes; never publish secrets or private database contents.

## Specs

S1: We are going to generate project documentation. This documentation is going to be for a formation

S2: where other colleagues of the formation will evaluate it. So it is very important to notice that they don'that

S3: know anything about the project.

S4: Divde the documentation in smaller task and complete it one by one

S5: You can make me suggestsions to improve the documentation and it's content. We can review together.

S6: The documentation will be written into a readme file in the root of the git repository. Also

S7: it must be spread by the code with references between the readme file and the code.

S82: Running many things will require an API key. Not everyone will want to spend their money on doing it.

S83: Make it simpler to evaluate your project by recording a small video or including screenshots. Show these parts of your running application:

S84: User prompt and the agent response

S86: Your monitoring dashboard

S87: If you deployed your project, you don't have to keep it running until evaluation finishes. You can record a demo or include screenshots instead.

S88: #Application instalation

S89: - A installation folder must be created with a backup of the existing database

S90: - Inside it a back up of the postgre database must exists and an explication of how to install it

S91: and configure the different applications against it

S92: -This must be referenced from the original readme.md

S93: # Documentation parts

S94: ## Web application UI

S95: -In the documentation you must explain the different screens the application has and the agents

S96: involved in them.

S97: - You must include how to the navigation between screens is spected with a diagram that

S98: is readable in the markdown of the readme file.

S99: - Also instructios of how to run the application, how to configure the database and the openai key must be included.

S100: ## Judge Web Application

S101: - You must include how to run it and explain how it works and it's purpose indicating examples of files

S102: users can open to see how it looks.

S103: ## Agent Framework

S104: - Explain the common agent framework we created over Microsoft Agent Framework and it's capabilities

S105: - Provide links to source code for the relavant parts

S106: - Also explain how monitoring is integrated with the framework to provide capabilities to all agents

S107: ## Agents

S108: - You must specify per agent which tools does it use

S109: - How it works

S110: - Explain it's details

S111: - The input data they expect explaining each field

S112: - The output data they generate explaining each fiedl

S113: - Their tools and how they work with them. If the agent is free to invoke them or a rag is donde by

S114: the application.

S115: - Explain the expected flow of tools the agent will do with expected restrictions. You can provide a diagram for this also.

S116: - Explain which capabilities of our agent framework they are using.

S117: - Provide links to source code for the relavant parts

S118: ## Agent flow

S119: - Some agents interact with each other and whith the user in a process

S120: - you must explain the flow and orchestation between agents.

S121: ## Agent testing

S122: - You must explain which tests run which agents, what the test testes.

S123: - How it works and how to configure it

S124: - Theese are tests that invoke the agents not application tests.

S125: - Also the user must know how to run the tests and how to inspect the results.

S126: - Create per test a diagram that can be viewed in the readme with the flow of data of the tests.

S127: - Provide links to source code for the relevant parts. This is relevant to judges and tests that uses the model with the api key

S128: ## Agent Judges

S129: - Some agents like extraction, verification and search have judges.

S130: - Explain how each of the judges work.

S131: - Explain where the current escenarios files exists in the repository.

S132: - Explain how to run the judge to generate data that the user will evaluate.

S133: - Explain how to run the judge to genrate data that the llm will automatically evaluate.

S134: - Explain how a colleague could create a new csv file with new tests, generate the tests for human,

S135: for the llm and see them in the web.

S136: - Explain how to ingest that data with the web.

S137: - Provide links to source code for the relvant parts. Judge tests

S138: # Documentation organization

S139: - If you whink this is much information for a unique readme file.

S140: - You could create a resume for each section in the readme file

S141: and create a link to another readme file in the repository with detailed information.

S142: ## Format

S143: - All information must be created in .md files and must be reviewable in this files, also diagrams.

S144: - You can create draw.io diagrams as extra representation of what is shown in the .md files

S145: - This must be linked from the .md file and also in the main readme you can explain how to install

S146: localy draw.io or how to see the diagrams in web.

S147: - You need to add links to source files on the relevant parts. This is more important regarding Agents that is the principal topic of the Project

S148: - You can create draw.io diagrams shown from an HTML to explain how components interact between them. Agents, tools, database etc...

S149: - Leave main document file in the readme.md file

S150: - Related linked information must be in documentation folder

S151: - Language, English is the main language but a copy of the files in spanish is also required with this convention filename-es.md

S152: ## Monitoring

S153: - Also explain the monitoring process

S154: - Which technlogies are used

S155: - Which agents have monitoring

S156: - How we can see monitoring results.

S157: - In this section i will link manually some images.

S158: ## Database

S159: - Explain the database tables one by one with it's purpose

S160: - Explain each database field with it's purpose and business logic restrictions.

S161: ## Open AI

S162: - Explain in the different applications and tests how to configure openaikey to run it.

S163: # Another tasks not related with documentation

S164: ## Execute the search judge to generate the json file for the human and the llm with the csv in evaluations.

## Tasks

T1 | all applicable S# above | inline sequential | done | commit: 7b3cabf | Document problem, reviewer path and repository structure
T2 | all applicable S# above | inline sequential | done | commit: 20b634c | Document applications, navigation and configuration
T3 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 0831241, 640aa14, 7d9ae70, 2dcfcba | Document framework, agents, contracts and orchestration
T4 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 024bdb1 | Document database dictionary and safe installation
T5 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 1dacfa4 | Document agent tests, judges and evaluation workflows
T6 | all applicable S# above | sequential integration, bounded parallel documentation writers | blocked | commit: 98cc525, dfc77aa; partial execution exit 2, runtime diagnosis required outside documentation | Generate search judge human and LLM artifacts
T7 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 6534969 | Document monitoring and agent evaluation evidence
T8 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: final integration commit | Complete Spanish copies and verify documentation links

## Log

L1 — Original request:

We are going to generate project documentation. This documentation is going to be for a formation
where other colleagues of the formation will evaluate it. So it is very important to notice that they don'that
know anything about the project.

Divde the documentation in smaller task and complete it one by one

You can make me suggestsions to improve the documentation and it's content. We can review together.
The documentation will be written into a readme file in the root of the git repository. Also
it must be spread by the code with references between the readme file and the code.
Running many things will require an API key. Not everyone will want to spend their money on doing it.

Make it simpler to evaluate your project by recording a small video or including screenshots. Show these parts of your running application:
User prompt and the agent response
Your monitoring dashboard
If you deployed your project, you don't have to keep it running until evaluation finishes. You can record a demo or include screenshots instead.

#Application instalation
- A installation folder must be created with a backup of the existing database
- Inside it a back up of the postgre database must exists and an explication of how to install it
and configure the different applications against it
-This must be referenced from the original readme.md

# Documentation parts

## Web application UI
-In the documentation you must explain the different screens the application has and the agents
involved in them.
- You must include how to the navigation between screens is spected with a diagram that
is readable in the markdown of the readme file.
- Also instructios of how to run the application, how to configure the database and the openai key must be included.


## Judge Web Application
- You must include how to run it and explain how it works and it's purpose indicating examples of files
users can open to see how it looks.
## Agent Framework
- Explain the common agent framework we created over Microsoft Agent Framework and it's capabilities
- Provide links to source code for the relavant parts
- Also explain how monitoring is integrated with the framework to provide capabilities to all agents

## Agents
- You must specify per agent which tools does it use
- How it works
- Explain it's details
- The input data they expect explaining each field
- The output data they generate explaining each fiedl
- Their tools and how they work with them. If the agent is free to invoke them or a rag is donde by
the application.
- Explain the expected flow of tools the agent will do with expected restrictions. You can provide a diagram for this also.
- Explain which capabilities of our agent framework they are using.
- Provide links to source code for the relavant parts

## Agent flow
- Some agents interact with each other and whith the user in a process
- you must explain the flow and orchestation between agents.

## Agent testing
- You must explain which tests run which agents, what the test testes.
- How it works and how to configure it
- Theese are tests that invoke the agents not application tests.
- Also the user must know how to run the tests and how to inspect the results.
- Create per test a diagram that can be viewed in the readme with the flow of data of the tests.
- Provide links to source code for the relevant parts. This is relevant to judges and tests that uses the model with the api key

## Agent Judges
- Some agents like extraction, verification and search have judges.
- Explain how each of the judges work.
- Explain where the current escenarios files exists in the repository.
- Explain how to run the judge to generate data that the user will evaluate.
- Explain how to run the judge to genrate data that the llm will automatically evaluate.
- Explain how a colleague could create a new csv file with new tests, generate the tests for human,
for the llm and see them in the web.
- Explain how to ingest that data with the web.
- Provide links to source code for the relvant parts. Judge tests

# Documentation organization
- If you whink this is much information for a unique readme file.
- You could create a resume for each section in the readme file
and create a link to another readme file in the repository with detailed information.

## Format
- All information must be created in .md files and must be reviewable in this files, also diagrams.
- You can create draw.io diagrams as extra representation of what is shown in the .md files
- This must be linked from the .md file and also in the main readme you can explain how to install
localy draw.io or how to see the diagrams in web.
- You need to add links to source files on the relevant parts. This is more important regarding Agents that is the principal topic of the Project
- You can create draw.io diagrams shown from an HTML to explain how components interact between them. Agents, tools, database etc...
- Leave main document file in the readme.md file
- Related linked information must be in documentation folder
- Language, English is the main language but a copy of the files in spanish is also required with this convention filename-es.md

## Monitoring
- Also explain the monitoring process
- Which technlogies are used
- Which agents have monitoring
- How we can see monitoring results.
- In this section i will link manually some images.

## Database
- Explain the database tables one by one with it's purpose
- Explain each database field with it's purpose and business logic restrictions.

## Open AI
- Explain in the different applications and tests how to configure openaikey to run it.

# Another tasks not related with documentation

## Execute the search judge to generate the json file for the human and the llm with the csv in evaluations.


L2 — Exploration: .NET primary implementation, Python prototype; database contains account hashes and authored content. Search runner requires authorized actor/timeline/project IDs. Existing dirty files are out of scope.

L3 — User: continua hasta el final, no pares para pedirme permiso

L4 — User database authorization: puedes hacer backup de la base de datos a la que tiene que conexion la app web porque son datos de prueba

L5 — Verification: 26 Markdown files, 448 relative links, Spanish pairs and balanced fences passed. Recorded CSV and Human/LLM SHA-256 values match bytes; local attributes preserve those bytes. Independent verifier found stale pending-run/backup prose; parent corrected and structurally checked it, without a second independent review. No provider-key pattern found in scanned new prose/artifacts.

L6 — Backup: pg_dump/archive list/restore exit 0; isolated restored database retains 11 entries and 134 facts. Original untouched. Account access, external attachments and clean-machine startup remain unverified. Live search run exit 2, human13/LLM12/comparison25, 9 failed captures; artifacts preserved, no blind retry. T6 is blocked on runtime failure diagnosis, not awaiting permission. Existing unrelated dirty files remain preserved. No push or merge.

L7 — Review slices: source documentation commits remain under approximately 400 authored lines; generated run records are larger evidence artifacts. Base branch already had unrelated historical commits relative to origin/main; no publishing/rebase performed. No meaningful RED for passive docs. Mermaid syntax was structurally checked, not visually rendered. No new full live-agent suite or dashboard-delivery check.
