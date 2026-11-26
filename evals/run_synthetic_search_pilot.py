"""Launch only the approved synthetic pilot in a telemetry-free child environment.

Usage: python evals/run_synthetic_search_pilot.py RUN_ID [--failed-cases]
The optional mode runs only the six failed cases (1-4, 7-8), never 5-6.
Requires an already built test assembly. No automatic build, restore or retry.
Existing OPENAI_API_KEY or dedicated test User Secrets supply credentials.
"""

import os
from pathlib import Path
import re
import subprocess
import sys


# Check the argument count first so the short-circuit test can safely read RUN_ID.
if (
    len(sys.argv) not in (2, 3)
    or not re.fullmatch(r"[A-Za-z0-9_-]+", sys.argv[1])
    or (len(sys.argv) == 3 and sys.argv[2] != "--failed-cases")
):
    raise SystemExit("Usage: python evals/run_synthetic_search_pilot.py RUN_ID [--failed-cases]")

# Resolve the repository root independently of the caller's working directory.
root = Path(__file__).resolve().parent.parent

# Pass through only the settings needed to start .NET and resolve pilot credentials.
allowed = {
    "PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "COMSPEC",
    "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP",
    "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA",
    "DOTNET_ROOT", "NUGET_PACKAGES", "OPENAI_API_KEY",
}

# Compare names case-insensitively but keep their original spelling in the child.
env = {key: value for key, value in os.environ.items() if key.upper() in allowed}

# Set the requested pilot mode explicitly and keep unrelated test gates closed.
env.update({
    "SYNTHETIC_PILOT_ROOT": str(root),
    "SYNTHETIC_PILOT_ID": sys.argv[1],
    "SYNTHETIC_PILOT_RUN": "0" if len(sys.argv) == 3 else "1",
    "SYNTHETIC_PILOT_FAILED_RUN_V2": "1" if len(sys.argv) == 3 else "0",
    "SYNTHETIC_PILOT_FAILED_ONLY": "1" if len(sys.argv) == 3 else "0",
    "PROJECT_TIMELINE_RUN_LIVE_AGENT_TESTS": "0",
    "PROJECT_TIMELINE_FACTS_POSTGRES_TESTS": "0",
    "OTEL_SDK_DISABLED": "true",
    "CORECLR_ENABLE_PROFILING": "0",
    "COR_ENABLE_PROFILING": "0",
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true",
})

# The allowlist drops inherited exporters, startup hooks, connection strings,
# and application configuration. Run only the named test in the existing build.
command = [
    "dotnet", "test", "dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj",
    "--no-build", "--no-restore", "-p:SkipClientBuild=true",
    "--filter", "FullyQualifiedName=ProjectTimeline.Tests.SyntheticSearchPilotTests.ExecuteOnceAndLeaveHumanRatingsUnset",
    "--logger", "console;verbosity=minimal",
]

# Let the child report its own failures; propagate its exit code without retrying.
try:
    result = subprocess.run(command, cwd=root, env=env, timeout=1200, check=False)
except subprocess.TimeoutExpired:
    raise SystemExit("Pilot launch timed out. Preserve run reservation and partial evidence; do not rerun.")

raise SystemExit(result.returncode)
