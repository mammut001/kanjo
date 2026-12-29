"""Path-like model ids never leak a username or local path into shared outputs."""
import json
import os
import shutil
import sys
import tempfile
import unittest
from unittest import mock

FAMILY_SERVER_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "family-server"))
if FAMILY_SERVER_DIR not in sys.path:
    sys.path.insert(0, FAMILY_SERVER_DIR)

from family_server.validation import check_privacy_backstop

from kanjo import export
from kanjo.config import Config
from kanjo.sources.base import Message, Session

MODELS = [
    "/Users/alice/models/Qwen3-Coder-30B-Q4_K_M.gguf",
    "/home/bob/llm/qwen.gguf",
    "C:\\Users\\carol\\models\\q.gguf",
    "~/models/local-model.safetensors",
]


def _sessions():
    out = []
    for i, model in enumerate(MODELS):
        s = Session(id="s%d" % i, agent="opencode", file="/x/%d" % i)
        s.messages.append(Message(ts=1793000000.0 + i, model=model, input=100, output=10, key="k%d" % i))
        out.append(s)
    return out


class PublicModelPathTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-model-paths-")
        self.env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": os.path.join(self.tmp, "data"),
            "KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
        })
        self.env.start()

    def tearDown(self):
        self.env.stop()
        shutil.rmtree(self.tmp)

    def assert_clean(self, doc):
        text = json.dumps(doc)
        for needle in ("Users", "home/", "alice", "bob", "carol", "\\\\", ".gguf", "~"):
            self.assertNotIn(needle, text)

    def test_public_summary_and_family_report(self):
        result = export.ScanResult(sessions=_sessions(), failed_files=[], stats={})
        doc = export.build_public_summary(config=Config(), scan_result=result, home=self.tmp)
        self.assert_clean(doc)
        self.assertIn("Qwen3-Coder-30B-Q4_K_M", doc["all_time"]["models_used"])
        result = export.ScanResult(sessions=_sessions(), failed_files=[], stats={})
        with mock.patch("kanjo.quota.quota_windows", return_value={}):
            report = export.build_family_report(config=Config(family_agents="all"), scan_result=result,
                                                home=self.tmp)
        self.assert_clean(report["summary"])
        self.assertIn("local-model", report["summary"]["all_time"]["models_used"])

    def test_ordinary_ids(self):
        prices = export.default_book()
        # The same model has one public name, whoever served it.
        for raw in ("openrouter/qwen/qwen3-max", "qwen/qwen3-max", "qwen3-max"):
            self.assertEqual(export._public_model_name(raw, "opencode", prices), "qwen3-max")
        self.assertEqual(export._public_model_name("my-local-model-high", "opencode", prices), "my-local-model")

    def test_server_backstop_rejects_relative_and_windows_paths(self):
        for value in ("Users/alice/models/x.gguf", "C:\\Users\\carol\\q.gguf", "home/bob/x"):
            body = json.dumps({"model": value}).encode("utf-8")
            self.assertIsNotNone(check_privacy_backstop(body), value)
        self.assertIsNone(check_privacy_backstop(json.dumps({"model": "qwen/qwen3-max"}).encode("utf-8")))


def _sample_tokens(total=100):
    return {"input": total, "output": 0, "cache_read": 0, "cache_write": 0, "thinking": 0, "total": total}


def _mobile_source_doc(models):
    by_model = [
        {"model": m, "agent": "opencode", "cost": 1.0, "credits": 0.0,
         "tokens": _sample_tokens(100), "estimated": True}
        for m in models
    ]
    by_model_by_day = [
        {"day": "2026-10-25", "agent": "opencode", "model": m, "cost": 1.0,
         "credits": 0.0, "tokens": _sample_tokens(100), "estimated": True}
        for m in models
    ]
    sessions = [
        {"id": "s%d" % i, "agent": "opencode", "label": "OpenCode",
         "started": "2026-10-25T10:00:%02dZ" % i, "ended": "2026-10-25T10:01:%02dZ" % i,
         "cwd": "/Users/alice/repo", "branch": "main", "models": [m],
         "cost": 1.0, "credits": 0.0, "tokens": _sample_tokens(100),
         "share": 1.0, "attribution": "cwd", "subagents": 0, "title": "hi"}
        for i, m in enumerate(models)
    ]
    total_cost = float(len(models))
    total_tokens = _sample_tokens(100 * len(models))
    return {
        "schema_version": 1,
        "generated_at": "2026-10-25T12:00:00Z",
        "generated_by": "kanjo test",
        "timezone": "UTC",
        "currency": "USD",
        "cost_note": export.COST_NOTE,
        "quota_windows": {},
        "subscriptions": {},
        "totals": {
            "cost": total_cost,
            "credits": 0.0,
            "tokens": total_tokens,
            "sessions": len(models) * 3,
            "first_active": "2026-10-25",
            "last_active": "2026-10-25",
            "unique_sessions": len(models) * 3,
        },
        "projects": [{
            "id": "/Users/alice/repo",
            "name": "repo",
            "remote": None,
            "paths": ["/Users/alice/repo"],
            "path_missing": False,
            "cost": total_cost,
            "credits": 0.0,
            "tokens": dict(total_tokens),
            "sessions": len(models),
            "first_active": "2026-10-25",
            "last_active": "2026-10-25",
            "by_agent": [{"agent": "opencode", "label": "OpenCode", "cost": total_cost,
                          "credits": 0.0, "tokens": dict(total_tokens), "sessions": len(models)}],
            "by_model": by_model,
            "by_model_by_day": by_model_by_day,
            "by_day": [{"day": "2026-10-25", "cost": total_cost, "credits": 0.0,
                        "tokens": total_tokens["total"],
                        "by_agent": {"opencode": total_cost},
                        "by_agent_tokens": {"opencode": total_tokens["total"]}}],
            "by_branch": [],
            "sessions_detail": sessions,
        }],
        "buckets": {
            "unattributed": {
                "cost": total_cost, "credits": 0.0, "tokens": dict(total_tokens),
                "sessions": len(models), "first_active": "2026-10-25", "last_active": "2026-10-25",
                "by_model_by_day": [dict(r) for r in by_model_by_day],
                "sessions_detail": [dict(s) for s in sessions],
            },
            "excluded": {
                "cost": total_cost, "credits": 0.0, "tokens": dict(total_tokens),
                "sessions": len(models), "first_active": "2026-10-25", "last_active": "2026-10-25",
                "by_model_by_day": [dict(r) for r in by_model_by_day],
                "sessions_detail": [dict(s) for s in sessions],
            },
            "parse_failed": {"sessions": 0, "files": []},
        },
        "perf_by_day": [
            {"day": "2026-10-25", "agent": "opencode", "model": m,
             "o": 100, "g": 2.0, "n": 1, "th": {"10": 1}}
            for m in models
        ],
    }


class MobileModelPathTest(unittest.TestCase):
    def test_strips_posix_and_windows_paths_everywhere_and_keeps_totals(self):
        models = MODELS + [
            "/Users/dave/models/",
            "openrouter/qwen/qwen3-max",
            "my-local-model-high",
        ]
        expected = [
            "Qwen3-Coder-30B-Q4_K_M",
            "qwen",
            "q",
            "local-model",
            "model",
            "openrouter/qwen/qwen3-max",
            "my-local-model-high",
        ]
        doc = _mobile_source_doc(models)
        before = json.dumps(doc, sort_keys=True)
        mob = export.mobile_document(doc)

        self.assertEqual(json.dumps(doc, sort_keys=True), before)
        self.assertEqual(mob["totals"], doc["totals"])
        text = json.dumps(mob)
        for needle in ("/Users/", "Users", "home/", "alice", "bob", "carol", "dave", "\\\\", ".gguf", "~"):
            self.assertNotIn(needle, text)

        proj = mob["projects"][0]
        self.assertEqual([r["model"] for r in proj["by_model"]], expected)
        self.assertEqual([r["model"] for r in proj["by_model_by_day"]], expected)
        self.assertEqual([s["models"][0] for s in proj["sessions_detail"]], expected)
        for name in ("unattributed", "excluded"):
            self.assertEqual([r["model"] for r in mob["buckets"][name]["by_model_by_day"]], expected)
            self.assertEqual([s["models"][0] for s in mob["buckets"][name]["sessions_detail"]], expected)
        self.assertEqual([r["model"] for r in mob["perf_by_day"]], expected)

    def test_collisions_stay_separate_and_deterministic(self):
        models = [
            "/Users/alice/models/Qwen3.gguf",
            "/Users/bob/models/Qwen3.gguf",
            "Qwen3",
            "Qwen3 (2)",
        ]
        expected = ["Qwen3 (3)", "Qwen3 (4)", "Qwen3", "Qwen3 (2)"]
        doc = _mobile_source_doc(models)
        before = json.dumps(doc, sort_keys=True)
        mob = export.mobile_document(doc)

        self.assertEqual(json.dumps(doc, sort_keys=True), before)
        self.assertEqual(mob["totals"], doc["totals"])
        self.assertNotIn("/Users/", json.dumps(mob))
        self.assertEqual(len(mob["projects"][0]["by_model"]), len(models))
        self.assertEqual([r["model"] for r in mob["projects"][0]["by_model"]], expected)
        self.assertEqual([r["model"] for r in mob["projects"][0]["by_model_by_day"]], expected)
        self.assertEqual([s["models"][0] for s in mob["projects"][0]["sessions_detail"]], expected)
        self.assertEqual([r["model"] for r in mob["perf_by_day"]], expected)
        for name in ("unattributed", "excluded"):
            self.assertEqual([r["model"] for r in mob["buckets"][name]["by_model_by_day"]], expected)
            self.assertEqual([s["models"][0] for s in mob["buckets"][name]["sessions_detail"]], expected)

        reversed_doc = _mobile_source_doc(list(reversed(models)))
        reversed_mob = export.mobile_document(reversed_doc)
        self.assertEqual([r["model"] for r in reversed_mob["projects"][0]["by_model"]], list(reversed(expected)))

    def test_document_without_paths_is_identical(self):
        models = ["claude-opus-5-5", "openrouter/qwen/qwen3-max", "my-local-model-high"]
        doc = _mobile_source_doc(models)
        before = json.dumps(doc, sort_keys=True)
        mob = export.mobile_document(doc)

        self.assertEqual(json.dumps(doc, sort_keys=True), before)
        self.assertEqual(mob["totals"], doc["totals"])
        self.assertEqual(mob["projects"][0]["by_model"], doc["projects"][0]["by_model"])
        self.assertEqual(mob["projects"][0]["by_model_by_day"], doc["projects"][0]["by_model_by_day"])
        self.assertEqual(
            [s["models"] for s in mob["projects"][0]["sessions_detail"]],
            [s["models"] for s in doc["projects"][0]["sessions_detail"]],
        )
        self.assertEqual(mob["perf_by_day"], doc["perf_by_day"])
        for name in ("unattributed", "excluded"):
            self.assertEqual(
                mob["buckets"][name]["by_model_by_day"],
                doc["buckets"][name]["by_model_by_day"],
            )


if __name__ == "__main__":
    unittest.main()
