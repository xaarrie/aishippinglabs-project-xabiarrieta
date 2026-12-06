# Agentic development: an experiment and retrospective

[Español](agentic-development-es.md) · [Documentation index](index.md)

I set out to build this project agentically to learn where an unstructured, autonomous development workflow breaks down. My main lesson is that capable models and a helpful harness cannot make a vague specification precise. This is my account and my interpretation of the experience, not an audit or a benchmark.

## Goal and context

My organization has more than 30 developers working on one project and wants to expand its use of AI. I wanted to ask questions and experiment from scratch: identify problems to avoid and weaknesses in a normal, unstructured workflow before scaling the approach.

I distinguish four levels of adoption:

1. Ask an LLM questions and perform the work manually.
2. Produce small, independent, low-risk changes or artifacts that a person can review.
3. Produce larger blocks of code or small prototypes, reviewed by people with deep context.
4. Develop autonomously without manual coding, with changes at a volume that is hard for a person to follow.

I had daily experience at levels 1 and 2 and had built some level 3 prototypes, always in isolation from other people's work. This project was an attempt at level 4. I describe it as developed entirely agentically, **with one explicit exception**: during the course I manually created a small initial piece of the agent framework; agents completed the framework example afterward.

Coding agents change the repository. They are distinct from the agents that run *inside* the application to extract, review or search information. A second course goal was to create our own framework over Microsoft Agent Framework to structure those runtime services. In my organization's experience, different people and frameworks had produced five or six ways to implement the same cases, with agent code scattered across projects, no central way to manage usage or sessions, and an unwanted dependency on Foundry services. The framework here is a much smaller example of what we achieved through the course; see the [framework guide](agent-framework.md) for its actual scope.

## What went wrong

At the start, I considered our organization immature in its use of AI. We were choosing small Foundry models for lower cost rather than better results. The models used included DeepSeek Flash and, as a more advanced model, gpt-luna-5.6; these names are labels from my account, not provider ID mappings or availability claims.

The project idea itself was unclear because many of the subjects were new to me. I brought my usual workflow: develop an idea, see it work, then refactor it. It did not transfer well to autonomous development at this volume. Initially I lacked an appropriate harness and specific coding rules, and my instructions, specifications and prompts were vague. The amount of agent-produced information and its lack of structure made it difficult to regain control.

The consequences I saw included patterns that were hard for me to understand and excessive complexity in both code and application behavior. The agent often manipulated JSON rather than using typed framework methods. My hypothesis is that Microsoft Agent Framework's relative novelty may have contributed; I cannot establish that as the cause. Python examples from the course in the repository also confused the coding agent about languages.

The biggest problem was overcomplexity around search, evaluation and extraction. The agent tried to solve everything at once without accounting for the volume of text, search results and facts to reconcile. In my experience the application repeatedly failed against tool-call and content limits for facts and reviews.

## Human-led recovery

Our organization obtained OpenAI subscriptions and we began using more capable models. In gentle-shell I initially configured model profiles cautiously to conserve usage; the state of the project eventually led me to raise the profiles and use **Sol** as orchestrator. The agents inside the application continued using the course's gpt-4o-mini during this period. Separately, by the time the application became viable, we were using **Astra** models for coding with the OpenAI subscription. Sol and Astra are my labels in this account, not claims about provider identifiers or current availability.

The decisive intervention was mine: I had to respecify the application flows. In my assessment, the model was influenced by the existing content and kept trying unsuccessfully to optimize tool and context limits instead of changing the flow.

I decided that snapshots were unnecessary for the approach I wanted: identified facts should be the source of truth. Avoiding repeated reads of entries would also reduce context and the risk of inconsistencies when an entry contains both correct and incorrect facts after reconciliation. I redesigned reconciliation around one fact at a time: a fact judged correct would be marked accepted and included when reconciling the next; conflicts would be resolved by asking the user and invalidating the necessary facts. In my experience, this substantially reduced context and agent calls and made conflicts easier for a person to resolve individually; this account does not present a numerical benchmark for that improvement. After this work, the application started to improve and its construction became viable.

These are retrospective design decisions, **not** a claim that every snapshot was removed or that acceptance is now automatic. For current behavior, consult the [fact lifecycle](../dotnet/docs/timeline-facts.md), [review and reconciliation guide](review-agents.md) and [framework guide](agent-framework.md).

## Models, time and the cost of lost context

In my opinion, model size matters: I try to choose a model capable of the work while keeping usage within the subscription period. In my usage experience, OpenAI and other providers' limits reset weekly, which helped me plan; this is not a universal subscription promise. We created cheap, medium, high and extra profiles. I now use extra for demanding work and switch to cheap for translations and similar tasks. The difference is noticeable to me, but the specification remains the key.

It took **more than 60 hours**, by my account, to put things back in order. Repairing the accumulated problems was difficult. Another unresolved concern is how a developer maintains an understanding of what the application does as agents change it. I believe that, had 30 developers been involved instead of just me, the resulting situation would have been impossible to resolve; that is my judgment, not a measured result.

## Lessons and actions

1. **Write concise, considered specifications with architecture and design.** This is not a recommendation for SDD specifically. Gentle-shell uses ODD, but ODD does not repair vague specifications.
2. **Establish a team methodology**, especially for large projects. Even on small projects, a good specification can support more autonomous agent work.
3. **Fit agents and their artifacts into the entire SDLC.** Determine how each stage supplies and uses the artifacts agents need, rather than treating coding in isolation.
4. **Use a harness to standardize practice, not to replace specification.** It can help a team of 30 work consistently and embed development and code-quality practices; those practices were not applied to this project. I found the gentle-shell meta-harness over pi convenient and better than developing through VS Code or Visual Studio, but it was neither the main constraint nor the main reason for success. I would distribute harness guidance per project from a standard repository and make it interpretable by different tools: we started with VS Code, tried OpenCode, and now use pi with gentle-shell. Tools change.
