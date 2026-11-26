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

S7: it must be spread by the code with references between the readme file and the code. I will exaplaine now

S8: what will be evaluated for the documentation quality:

S9: # Problem Description

S10: This criterion evaluates how well you describe the problem your project solves.

S11: oring:

S12: The problem is not described in README.md: 0 points

S13: The problem is described briefly or unclearly: 1 point

S14: README.md contains a well-described problem statement and it's clear what the project is solving: 2 points

S15: # Knowledge Base and Retrieval

S16: This criterion evaluates your use of a knowledge base and retrieval methods. In our case the postgre database

S17: is the knowledge base.

S18: No knowledge database is used in the project: 0 points

S19: A knowledge base is used: 1 point

S20: A knowledge base is used, retrieval is properly evaluated, the best performing search approach is used, and everything is documented: 2 points

S21: # Agents and LLM

S22: This criterion evaluates how you use LLMs and tools in your agent.

S23: Scoring:

S24: No LLM is used: 0 points

S25: LLM is used with no tools: 1 point

S26: LLM is used with one tool or with a pre-defined workflow like RAG, documented: 2 points

S27: LLM is used with multiple tools, the tools are documented: 3 points

S28: # Code Organization

S29: This criterion evaluates how well your code is organized.

S30: Scoring:

S31: No clear code organization: 0 points

S32: All the code is only in Jupyter notebooks but README.md describes well which notebook contains what: 1 point

S33: The code is organized into a Python project with a clear and well-described structure in README or other docs: 2 points

S34: # Testing regarding agents.

S35: This criterion evaluates your testing strategy.

S36: Scoring:

S37: No tests: 0 points

S38: Unit tests only: 1 point

S39: Unit tests and judge tests (with or without a framework), clearly documented how to run them: 2 points

S40: # Evaluation

S41: This criterion evaluates how you evaluate your agent performance.

S42: Scoring:

S43: No evaluation: 0 points

S44: LLM-based evaluation based on a ground truth dataset, README describes how to run evaluation: 2 points

S45: LLM-based evaluation based on a ground truth dataset plus evaluation used for tuning parameters like prompt, chunking, or model, with or without a framework, all documented: 3 points

S46: Evaluation bonus points (checklist):

S47: [ ] Hand-crafted ground truth dataset instead of an LLM-generated one, documented: 2 points

S48: [ ] Manual evaluation against the ground truth dataset, documented: 2 points

S49: # Monitoring

S50: This criterion evaluates your monitoring setup.

S51: Scoring:

S52: No monitoring: 0 points

S53: Logs are collected: 1 point

S54: Logs are collected and displayed in a monitoring dashboard, the process is described in the README, it's clear how logs are processed and how to access the monitoring dashboard: 2 points

S55: You can use frameworks including OpenTelemetry backends or implement monitoring without frameworks.

S56: Monitoring bonus points (checklist):

S57: [ ] User feedback is collected and documented: 1 point

S58: [ ] It's possible to automatically turn some logs into a ground truth dataset and run evaluations on them: 2 points

S59: # Reproducibility

S60: This criterion evaluates how easy it is to reproduce your project.

S61: Scoring:

S62: No instructions how to run the code, data is missing or not accessible: 0 points

S63: Instructions are incomplete, or instructions are complete but data is missing or not accessible: 1 point

S64: Instructions are clear and complete: README describes how to set up the project, install dependencies, run the main application, and the data is accessible: 2 points

S65: # Best Coding Practices

S66: These are bonus points for following best coding practices.

S67: Bonus points (checklist):

S68: [ ] Containerization: Docker and/or docker-compose are used for all the dependencies: 1 point

S69: [ ] Docker-compose up starts the entire system with the main agent application and all the other dependencies: 2 points

S70: [ ] Makefile: there is a makefile that makes running things easier: 1 point

S71: [ ] Dependency management and virtual environment: uv or a similar tool is used: 1 point

S72: [ ] CI/CD for running tests, evaluations, and/or deployment: 2 points

S73: # Documentation tips

S74: ## Target Readers

S75: When you create your documentation, keep two target readers in mind:

S76: Your peers who will review your project

S77: ## Peers as Reviewers

S78: Peers will review your code to evaluate your project fairly. Some reviewers will want to run your code to reproduce it entirely. Make sure your README contains all the important information for all the criteria. Otherwise some people may miss your evaluations if they take long to discover them.

S79: A few things to keep in mind:

S80: Include self-evaluation at the end

S81: ## Making Your Project Easy to Evaluate

S82: Running many things will require an API key. Not everyone will want to spend their money on doing it.

S83: Make it simpler to evaluate your project by recording a small video or including screenshots. Show these parts of your running application:

S84: User prompt and the agent response

S85: Evaluation results in README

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

S165: ## Show me in a message an estimated calification for my project with all the requirements that you saw in the documentation process.

## Tasks

T1 | all applicable S# above | inline sequential | done | commit: 7b3cabf | Document problem, reviewer path and repository structure
T2 | all applicable S# above | inline sequential | done | commit: 20b634c | Document applications, navigation and configuration
T3 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 0831241, 640aa14, 7d9ae70, 2dcfcba | Document framework, agents, contracts and orchestration
T4 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 024bdb1 | Document database dictionary and safe installation
T5 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 1dacfa4 | Document agent tests, judges and evaluation workflows
T6 | all applicable S# above | sequential integration, bounded parallel documentation writers | blocked | commit: 98cc525, dfc77aa; partial execution exit 2, runtime diagnosis required outside documentation | Generate search judge human and LLM artifacts
T7 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: 6534969 | Document monitoring and evidence-based rubric assessment
T8 | all applicable S# above | sequential integration, bounded parallel documentation writers | done | commit: final integration commit | Complete Spanish copies and verify documentation links

## Log

L1 — Original request:

We are going to generate project documentation. This documentation is going to be for a formation
where other colleagues of the formation will evaluate it. So it is very important to notice that they don'that
know anything about the project.

Divde the documentation in smaller task and complete it one by one

You can make me suggestsions to improve the documentation and it's content. We can review together.
The documentation will be written into a readme file in the root of the git repository. Also
it must be spread by the code with references between the readme file and the code. I will exaplaine now
what will be evaluated for the documentation quality:

# Problem Description
This criterion evaluates how well you describe the problem your project solves.
oring:

The problem is not described in README.md: 0 points
The problem is described briefly or unclearly: 1 point
README.md contains a well-described problem statement and it's clear what the project is solving: 2 points

# Knowledge Base and Retrieval
This criterion evaluates your use of a knowledge base and retrieval methods. In our case the postgre database
is the knowledge base.
No knowledge database is used in the project: 0 points
A knowledge base is used: 1 point
A knowledge base is used, retrieval is properly evaluated, the best performing search approach is used, and everything is documented: 2 points

# Agents and LLM
This criterion evaluates how you use LLMs and tools in your agent.

Scoring:

No LLM is used: 0 points
LLM is used with no tools: 1 point
LLM is used with one tool or with a pre-defined workflow like RAG, documented: 2 points
LLM is used with multiple tools, the tools are documented: 3 points

# Code Organization
This criterion evaluates how well your code is organized.

Scoring:

No clear code organization: 0 points
All the code is only in Jupyter notebooks but README.md describes well which notebook contains what: 1 point
The code is organized into a Python project with a clear and well-described structure in README or other docs: 2 points

# Testing regarding agents.
This criterion evaluates your testing strategy.

Scoring:

No tests: 0 points
Unit tests only: 1 point
Unit tests and judge tests (with or without a framework), clearly documented how to run them: 2 points

# Evaluation
This criterion evaluates how you evaluate your agent performance.

Scoring:

No evaluation: 0 points
LLM-based evaluation based on a ground truth dataset, README describes how to run evaluation: 2 points
LLM-based evaluation based on a ground truth dataset plus evaluation used for tuning parameters like prompt, chunking, or model, with or without a framework, all documented: 3 points
Evaluation bonus points (checklist):

[ ] Hand-crafted ground truth dataset instead of an LLM-generated one, documented: 2 points
[ ] Manual evaluation against the ground truth dataset, documented: 2 points

# Monitoring
This criterion evaluates your monitoring setup.

Scoring:

No monitoring: 0 points
Logs are collected: 1 point
Logs are collected and displayed in a monitoring dashboard, the process is described in the README, it's clear how logs are processed and how to access the monitoring dashboard: 2 points
You can use frameworks including OpenTelemetry backends or implement monitoring without frameworks.

Monitoring bonus points (checklist):

[ ] User feedback is collected and documented: 1 point
[ ] It's possible to automatically turn some logs into a ground truth dataset and run evaluations on them: 2 points

# Reproducibility
This criterion evaluates how easy it is to reproduce your project.

Scoring:

No instructions how to run the code, data is missing or not accessible: 0 points
Instructions are incomplete, or instructions are complete but data is missing or not accessible: 1 point
Instructions are clear and complete: README describes how to set up the project, install dependencies, run the main application, and the data is accessible: 2 points

# Best Coding Practices
These are bonus points for following best coding practices.

Bonus points (checklist):

[ ] Containerization: Docker and/or docker-compose are used for all the dependencies: 1 point
[ ] Docker-compose up starts the entire system with the main agent application and all the other dependencies: 2 points
[ ] Makefile: there is a makefile that makes running things easier: 1 point
[ ] Dependency management and virtual environment: uv or a similar tool is used: 1 point
[ ] CI/CD for running tests, evaluations, and/or deployment: 2 points

# Documentation tips

## Target Readers
When you create your documentation, keep two target readers in mind:

Your peers who will review your project

## Peers as Reviewers
Peers will review your code to evaluate your project fairly. Some reviewers will want to run your code to reproduce it entirely. Make sure your README contains all the important information for all the criteria. Otherwise some people may miss your evaluations if they take long to discover them.

A few things to keep in mind:

Include self-evaluation at the end

## Making Your Project Easy to Evaluate
Running many things will require an API key. Not everyone will want to spend their money on doing it.

Make it simpler to evaluate your project by recording a small video or including screenshots. Show these parts of your running application:
User prompt and the agent response
Evaluation results in README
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

## Show me in a message an estimated calification for my project with all the requirements that you saw in the documentation process.


L2 — Exploration: .NET primary implementation, Python prototype; database contains account hashes and authored content. Search runner requires authorized actor/timeline/project IDs. Existing dirty files are out of scope.

L3 — User: continua hasta el final, no pares para pedirme permiso

L4 — User database authorization: puedes hacer backup de la base de datos a la que tiene que conexion la app web porque son datos de prueba

L5 — Verification: 26 Markdown files, 448 relative links, Spanish pairs and balanced fences passed. Recorded CSV and Human/LLM SHA-256 values match bytes; local attributes preserve those bytes. Independent verifier found stale pending-run/backup prose; parent corrected and structurally checked it, without a second independent review. No provider-key pattern found in scanned new prose/artifacts.

L6 — Backup: pg_dump/archive list/restore exit 0; isolated restored database retains 11 entries and 134 facts. Original untouched. Account access, external attachments and clean-machine startup remain unverified. Live search run exit 2, human13/LLM12/comparison25, 9 failed captures; artifacts preserved, no blind retry. T6 is blocked on runtime failure diagnosis, not awaiting permission. Existing unrelated dirty files remain preserved. No push or merge.

L7 — Review slices: source documentation commits remain under approximately 400 authored lines; generated run records are larger evidence artifacts. Base branch already had unrelated historical commits relative to origin/main; no publishing/rebase performed. No meaningful RED for passive docs. Mermaid syntax was structurally checked, not visually rendered. No new full live-agent suite or dashboard-delivery check.
