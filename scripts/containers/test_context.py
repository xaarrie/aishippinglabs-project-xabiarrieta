"""Offline tests for the generated context inventory, not Docker archive execution."""
import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("context", Path(__file__).with_name("update_context.py"))
context = importlib.util.module_from_spec(spec)
spec.loader.exec_module(context)


class ContextTests(unittest.TestCase):
    def test_test_stage_copies_additional_synthetic_corpora_explicitly(self):
        dockerfile = (context.ROOT / "Dockerfile").read_text(encoding="utf-8")
        test_stage = dockerfile.split("FROM build AS test", 1)[1].split("FROM mcr.microsoft.com/dotnet/aspnet:", 1)[0]
        copy_lines = [line for line in test_stage.splitlines() if line.startswith("COPY ")]
        names = ["reconciliation_judgment_scenarios.csv", "isolated_reconciliation_scenarios.csv",
                 "regeneration_scenarios.csv", "guided_pair_judgment_scenarios.csv"]
        for name in names:
            self.assertTrue(any("Evaluations/" + name in line and "./Evaluations/" in line for line in copy_lines))
        self.assertTrue(all("*" not in line for line in copy_lines))

    def test_additional_synthetic_corpora_are_exactly_allowlisted(self):
        with tempfile.TemporaryDirectory() as folder:
            old = context.ROOT
            context.ROOT = Path(folder)
            try:
                names = ["reconciliation_judgment_scenarios.csv", "isolated_reconciliation_scenarios.csv",
                         "regeneration_scenarios.csv", "guided_pair_judgment_scenarios.csv"]
                for name in names + ["private.csv"]:
                    path = context.ROOT / "Evaluations" / name
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_text("synthetic", encoding="utf-8")
                result = context.expected().splitlines()
                for name in names:
                    self.assertIn("!Evaluations/" + name, result)
                self.assertNotIn("!Evaluations/private.csv", result)
            finally:
                context.ROOT = old

    def test_only_required_files_are_listed(self):
        with tempfile.TemporaryDirectory() as folder:
            old = context.ROOT
            context.ROOT = Path(folder)
            try:
                files = ["dotnet/src/App/Main.cs", "dotnet/src/App/appsettings.json",
                         "dotnet/src/App/private.env", "dotnet/src/App/bin/Generated.cs",
                         "dotnet/.vs/Cache.cs", "evals/search_facts_evaluation_scenarios.csv",
                         "evals/search_facts.results.csv", "evals/private.labels.csv",
                         "dotnet/src/ProjectTimeline.EvaluationLabeler/wwwroot/labeler.js"]
                for name in files:
                    path = context.ROOT / name
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_text("private sentinel", encoding="utf-8")
                result = context.expected()
                allowed = [line[1:] for line in result.splitlines() if line.startswith("!")]
                self.assertIn("dotnet/src/App/Main.cs", allowed)
                self.assertIn("evals/search_facts_evaluation_scenarios.csv", allowed)
                self.assertIn("dotnet/src/ProjectTimeline.EvaluationLabeler/wwwroot/labeler.js", allowed)
                for name in files:
                    if name not in allowed:
                        self.assertNotIn("!" + name + "\n", result)
                self.assertNotIn("dotnet/src/App/appsettings.json", allowed)
                self.assertNotIn("dotnet/src/App/private.env", allowed)
                self.assertNotIn("dotnet/src/App/bin/Generated.cs", allowed)
                self.assertNotIn("dotnet/.vs/Cache.cs", allowed)
                self.assertNotIn("evals/search_facts.results.csv", allowed)
                self.assertNotIn("evals/private.labels.csv", allowed)
                self.assertTrue(all("*" not in name and not name.endswith("/") for name in allowed))
                self.assertEqual(result, context.expected())
            finally:
                context.ROOT = old


if __name__ == "__main__":
    unittest.main()
