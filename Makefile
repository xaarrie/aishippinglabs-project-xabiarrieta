# ENV_FILE must be an absolute path to a private Compose environment file.
ENV_FILE ?=
COMPOSE = docker compose --env-file "$(ENV_FILE)"

.PHONY: check-env up down logs test judge
check-env:
	@test -n "$(ENV_FILE)" && test -f "$(ENV_FILE)" || { echo 'Set ENV_FILE to an existing private environment file' >&2; exit 2; }

up: check-env
	$(COMPOSE) up --build --wait --wait-timeout 180 app

down: check-env
	$(COMPOSE) down

logs: check-env
	$(COMPOSE) logs --tail=100 -f app db

test: check-env
	$(COMPOSE) run --rm --build --no-deps test

# Paid execution is deliberately not implicit. Supply an external writable evaluations
# root with the required CSVs and a new test ID; the runner enforces its own validation.
judge: check-env
	@test "$(PAID_JUDGE)" = "yes" || { echo 'Set PAID_JUDGE=yes to acknowledge paid model calls' >&2; exit 2; }
	@test -n "$(JUDGE_TEST_ID)" || { echo 'Set a fresh JUDGE_TEST_ID' >&2; exit 2; }
	@case '$(JUDGE_SUITE)' in extraction|validation) ;; *) echo 'JUDGE_SUITE must be extraction or validation' >&2; exit 2;; esac
	@case '$(JUDGE_ROOT)' in /*) ;; *) echo 'JUDGE_ROOT must be an absolute path' >&2; exit 2;; esac
	@test -n "$$OPENAI_API_KEY" || { echo 'Set OPENAI_API_KEY privately in the shell' >&2; exit 2; }
	$(COMPOSE) build judge
	$(COMPOSE) run --rm --no-deps -e OPENAI_API_KEY -v '$(JUDGE_ROOT):/evaluations' judge run --no-build --no-restore --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- '$(JUDGE_SUITE)' --test-id '$(JUDGE_TEST_ID)' --evaluations-root /evaluations
