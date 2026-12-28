"""Logs of agents inside WSL. A temporary folder stands in for ``\\\\wsl.localhost``."""

import builtins
import contextlib
import io
import json
import os
import shutil
import sqlite3
import tempfile
import unittest
from unittest import mock

from kanjo import cli, config, disk, winsupport, wsl
from kanjo.cache import SessionCache
from kanjo.export import SOURCES, build_export, source_fingerprint
from kanjo.ledger import Ledger
from kanjo.sources.base import Message, Session, open_sqlite_ro

from tests.support import ALICE

HOME = "/home/me"
INSIDE = "/wsl.localhost/Ubuntu"
TOUCHING = [(os, name) for name in ("stat", "lstat", "listdir", "scandir", "open")] + [
    (os.path, name) for name in ("exists", "lexists", "isdir", "isfile", "getsize", "getmtime", "realpath")] + [
    (builtins, "open")]


class WslCase(unittest.TestCase):
    def setUp(self):
        self.tmp = os.path.realpath(tempfile.mkdtemp(prefix="kanjo-wsl-test-"))
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.addCleanup(wsl._drop_copies)
        self.share = os.path.join(self.tmp, "share")
        self.root = os.path.join(self.share, "Ubuntu")
        self.data = os.path.join(self.tmp, "data")
        self.running = {"ubuntu"}
        self.registered = [("Ubuntu", os.path.join(self.tmp, "image"), 1000)]
        env = {key: value for key, value in os.environ.items() if not key.startswith("KANJO_")}
        env.update({"KANJO_DATA_DIR": self.data, "KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
                    "KANJO_CONFIG_DIR": os.path.join(self.tmp, "config"), "KANJO_NO_NETWORK": "1",
                    "KANJO_CLAUDE_CONFIG": os.path.join(self.tmp, "no-claude.json")})
        asked = self.asked = []

        def running():
            asked.append(1)
            return set(self.running)

        for patch in (mock.patch.dict(os.environ, env, clear=True),
                      mock.patch.object(wsl, "SHARE", self.share + os.sep),
                      mock.patch.object(wsl, "enabled", lambda: wsl._on),
                      mock.patch.object(wsl, "installed", lambda: [r[0] for r in self.registered]),
                      mock.patch.object(wsl, "_registered", lambda: list(self.registered)),
                      mock.patch.object(wsl, "_running", running)):
            patch.start()
            self.addCleanup(patch.stop)
        self.addCleanup(self.turn, False)
        self.write("/etc/passwd", "root:x:0:0:root:/root:/bin/bash\nme:x:1000:1000::/home/me:/bin/bash\n")
        self.turn(True)

    def turn(self, on):
        wsl.use(on)
        wsl._seen = None

    def stop(self):
        self.running = set()
        wsl._seen = None

    def start(self):
        self.running = {"ubuntu"}
        wsl._seen = None

    def disk(self, path):
        return os.path.join(self.root, *path.strip("/").split("/"))

    def write(self, path, text):
        full = self.disk(path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)

    def repo(self, path, remote=None):
        self.write(path + "/.git/HEAD", "ref: refs/heads/main\n")
        self.write(path + "/.git/config", '[remote "origin"]\n\turl = %s\n' % remote if remote else "[core]\n")

    def claude(self, sid, cwd, tool_path=None):
        content = [{"type": "tool_use", "id": "t1", "name": "Edit", "input": {"file_path": tool_path}}] if tool_path else []
        self.write("%s/.claude/projects/slug/%s.jsonl" % (HOME, sid), json.dumps({
            "type": "assistant", "timestamp": "2026-10-02T19:48:05.461Z", "cwd": cwd, "sessionId": sid, "uuid": sid,
            "message": {"model": "claude-opus-5-5", "id": "msg_" + sid, "content": content,
                        "usage": {"input_tokens": 10, "output_tokens": 5}}}) + "\n")

    def export(self, cached=True):
        return build_export(config=config.Config(wsl_enabled=wsl._on), cache=SessionCache() if cached else None, home=ALICE)

    def where(self, doc):
        """session id -> project id"""
        found = {s["id"]: p["id"] for p in doc["projects"] for s in p["sessions_detail"]}
        for name in ("unattributed", "excluded"):
            found.update({s["id"]: name for s in doc["buckets"][name]["sessions_detail"]})
        return found

    @contextlib.contextmanager
    def hands_off(self):
        """Fail when anything looks below the share: on a real PC that starts the distribution."""
        touched, share = [], self.share.lower()

        def watch(real):
            def call(path, *args, **kwargs):
                if isinstance(path, (str, os.PathLike)) and os.fspath(path).replace("/", os.sep).lower().startswith(share):
                    touched.append(os.fspath(path))
                return real(path, *args, **kwargs)
            return call

        with contextlib.ExitStack() as stack:
            for owner, name in TOUCHING:
                stack.enter_context(mock.patch.object(owner, name, watch(getattr(owner, name))))
            yield
        self.assertEqual(touched, [])


class SwitchTest(WslCase):
    def test_nothing_is_looked_at_while_it_is_off(self):
        self.claude("s1", HOME + "/app")
        self.turn(False)
        with self.hands_off():
            self.assertEqual(self.where(self.export()), {})
        self.assertEqual(self.asked, [])

    def test_the_export_says_whether_it_is_on_only_where_wsl_is_installed(self):
        self.assertEqual(self.export()["config"]["wsl"], {"enabled": True})
        self.turn(False)
        self.assertEqual(self.export()["config"]["wsl"], {"enabled": False})
        self.registered = []
        self.assertNotIn("wsl", self.export()["config"])

    def test_the_config_command_stores_it(self):
        def run(*args):
            out, err = io.StringIO(), io.StringIO()
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = cli.main(["config", *args])
            return code, out.getvalue().strip()
        self.turn(False)
        self.assertEqual(run("get", "wsl.enabled"), (0, "wsl.enabled = false (default)"))
        self.assertEqual(run("set", "wsl.enabled", "true"), (0, "wsl.enabled = true (overrides)"))
        config.load()
        self.assertTrue(wsl._on)
        self.assertNotEqual(run("set", "wsl.enabled", "maybe")[0], 0)
        self.assertEqual(run("unset", "wsl.enabled"), (0, "wsl.enabled = false (default)"))
        self.assertFalse(wsl._on)

    def test_a_wrong_value_in_the_file_is_an_error(self):
        self.assertTrue(config.from_dict({"wsl": {"enabled": True}}).wsl_enabled)
        for wrong in ({"enabled": "yes"}, ["enabled"]):
            with self.assertRaises(config.ConfigError):
                config.from_dict({"wsl": wrong})

    def test_switching_it_off_hides_the_usage_and_on_brings_it_back(self):
        self.repo(HOME + "/app", "git@github.com:me/app.git")
        self.claude("s1", HOME + "/app")
        there = {"s1": "github.com/me/app"}
        self.assertEqual(self.where(self.export()), there)
        for step in (self.stop, self.start):
            step()
            self.assertEqual(self.where(self.export()), there)
            self.turn(False)
            with self.hands_off():
                self.assertEqual(self.where(self.export()), {})
            self.turn(True)
        self.assertEqual(self.where(self.export()), there)

    def test_the_fingerprint_follows_the_switch_and_the_distribution(self):
        self.claude("s1", HOME + "/app")
        seen = [source_fingerprint()]
        self.stop()
        with self.hands_off():
            seen.append(source_fingerprint())
        self.turn(False)
        seen.append(source_fingerprint())
        self.assertEqual(len(set(seen)), 3)


class ProjectTest(WslCase):
    def test_sessions_reach_the_projects_of_the_distribution(self):
        self.repo(HOME + "/app", "https://github.com/me/app.git")
        self.repo(HOME + "/local")
        os.makedirs(self.disk(HOME + "/notes"))
        self.claude("remote", HOME + "/app/src")
        self.claude("local", HOME + "/local")
        self.claude("folder", HOME + "/notes")
        self.claude("home", HOME, tool_path="~/app/readme.md")
        doc = self.export()
        self.assertEqual(self.where(doc), {
            "remote": "github.com/me/app", "home": "github.com/me/app",
            "local": INSIDE + HOME + "/local", "folder": INSIDE + HOME + "/notes"})
        self.assertFalse(any(p["path_missing"] for p in doc["projects"]))

    def test_a_worktree_belongs_to_its_repository(self):
        self.repo(HOME + "/app", "https://github.com/me/app.git")
        self.write(HOME + "/app/.git/worktrees/fix/gitdir", HOME + "/fix/.git\n")
        self.write(HOME + "/app/.git/worktrees/fix/commondir", "../..\n")
        self.write(HOME + "/fix/.git", "gitdir: %s/app/.git/worktrees/fix\n" % HOME)
        self.claude("s1", HOME + "/fix")
        self.assertEqual(self.where(self.export()), {"s1": "github.com/me/app"})
        shutil.rmtree(self.disk(HOME + "/fix"))  # still registered, so still known
        shutil.rmtree(os.path.join(self.tmp, "cache"))
        self.claude("s0", HOME + "/app")
        self.assertEqual(self.where(self.export())["s1"], "github.com/me/app")

    def test_nothing_is_stored_with_a_path_as_linux_writes_it(self):
        self.repo(HOME + "/app", "https://github.com/me/app.git")
        self.claude("s1", HOME, tool_path="/tmp/notes.md")
        log = self.disk(HOME + "/.claude/projects/slug/s1.jsonl")
        with open(log, encoding="utf-8") as handle:
            line = json.loads(handle.read())
        line.update(cwd=HOME + "/app", isSidechain=True, agentId="a1", uuid="u2")
        line["message"]["id"] = "msg_2"
        self.write(HOME + "/.claude/projects/slug/s1/subagents/agent-a1.jsonl", json.dumps(line) + "\n")
        with open(log, "a", encoding="utf-8", newline="\n") as handle:  # makes the session read its sub-agents' logs
            handle.write(json.dumps({"type": "cost-state", "startTime": 1790970480000, "modelUsage": {
                "claude-opus-5-5": {"inputTokens": 100, "outputTokens": 50}}}, separators=(",", ":")) + "\n")
        for _ in range(2):
            self.export()
            with open(log, "a", encoding="utf-8", newline="\n") as handle:  # a log grows between two refreshes
                line.update(cwd=HOME + "/app/src", isSidechain=False, uuid="u3")
                line["message"]["id"] = "msg_3"
                handle.write(json.dumps(line) + "\n")
        checked = 0
        for folder, _, names in os.walk(self.tmp):
            for name in names if not folder.startswith(self.share) else ():
                if name.endswith((".json", ".jsonl")):
                    with open(os.path.join(folder, name), encoding="utf-8") as handle:
                        text = handle.read()
                    checked += INSIDE in text
                    self.assertNotRegex(text, r'"(?:/home/me|/tmp)', name)
        self.assertGreater(checked, 1)

    def test_two_distributions_with_the_same_folder_stay_apart(self):
        self.repo(HOME + "/local")
        self.claude("s1", HOME + "/local")
        shutil.copytree(self.root, os.path.join(self.share, "Debian"))
        log = os.path.join(self.share, "Debian", "home", "me", ".claude", "projects", "slug")
        with open(os.path.join(log, "s1.jsonl"), encoding="utf-8") as handle:
            text = handle.read().replace("s1", "s2")
        os.remove(os.path.join(log, "s1.jsonl"))
        with open(os.path.join(log, "s2.jsonl"), "w", encoding="utf-8") as handle:
            handle.write(text)
        self.registered.append(("Debian", os.path.join(self.tmp, "image2"), 1000))
        self.running.add("debian")
        wsl._seen = None
        self.assertEqual(self.where(self.export()), {
            "s1": INSIDE + HOME + "/local", "s2": "/wsl.localhost/Debian" + HOME + "/local"})


class StoppedTest(WslCase):
    def test_a_stopped_distribution_keeps_its_usage_and_is_left_alone(self):
        self.repo(HOME + "/app", "https://github.com/me/app.git")
        self.repo(HOME + "/local")
        self.claude("s1", HOME + "/app")
        self.claude("s2", HOME + "/local")
        for cached in (True, False):
            before = self.export()
            self.stop()
            with self.hands_off():
                for _ in range(2):
                    after = self.export(cached)
                    self.assertEqual(after["totals"], before["totals"])
                    if cached:
                        self.assertEqual(self.where(after), self.where(before))
                        self.assertFalse(any(p["path_missing"] for p in after["projects"]))
            self.start()
        self.assertEqual(self.where(self.export()), self.where(before))

    def test_forgetting_deleted_logs_spares_the_ones_out_of_reach(self):
        self.claude("s1", HOME + "/app")
        self.export()
        for step in (self.stop, lambda: self.turn(False)):
            step()
            self.export()
            with self.hands_off():
                self.assertEqual(Ledger().forget_orphans(), 0)
        self.turn(True)
        self.start()
        os.remove(self.disk(HOME + "/.claude/projects/slug/s1.jsonl"))
        self.export()
        self.assertEqual(Ledger().forget_orphans(), 1)

    def test_a_guess_made_while_it_is_stopped_is_not_remembered(self):
        self.repo(HOME + "/app", "https://github.com/me/app.git")
        self.claude("s1", HOME + "/app")
        self.export()
        shutil.rmtree(os.path.join(self.tmp, "cache"))
        self.stop()
        self.assertEqual(len(self.where(self.export())), 1)
        self.start()
        self.assertEqual(self.where(self.export()), {"s1": "github.com/me/app"})

    def test_parsed_logs_are_kept_for_the_next_start(self):
        self.claude("s1", HOME + "/app")
        self.export()
        self.stop()
        self.export()
        self.start()
        with mock.patch.object(SOURCES["claude"], "parse_file", side_effect=AssertionError("read again")):
            self.assertEqual(len(self.where(self.export())), 1)


class FileTest(WslCase):
    def test_a_database_is_read_from_one_copy(self):
        path = self.disk(HOME + "/.local/share/opencode/opencode.db")
        os.makedirs(os.path.dirname(path))
        writer = sqlite3.connect(path)
        self.addCleanup(writer.close)
        writer.execute("PRAGMA journal_mode=WAL")
        writer.execute("CREATE TABLE t (n)")
        writer.execute("INSERT INTO t VALUES (1)")
        writer.commit()
        opened, connect = [], sqlite3.connect

        def watch(target, *args, **kwargs):
            opened.append(target)
            return connect(target, *args, **kwargs)

        def total():
            with open_sqlite_ro(path) as conn:
                return conn.execute("SELECT sum(n) FROM t").fetchone()[0]

        with mock.patch.object(sqlite3, "connect", watch):
            self.assertEqual([total(), total()], [1, 1])
            first = wsl._copies[path][1]
            writer.execute("INSERT INTO t VALUES (2)")
            writer.commit()
            self.assertEqual(total(), 3)
        self.assertFalse([target for target in opened if "share" in target.replace(self.tmp, "").lower().split("kanjo-wsl-")[0]])
        self.assertNotEqual(wsl._copies[path][1], first)
        self.assertFalse(os.path.exists(first))
        last = wsl._copies[path][1]
        wsl._drop_copies()
        self.assertFalse(os.path.exists(os.path.dirname(last)))

    def test_disk_cleaning_does_not_know_these_folders(self):
        self.claude("s1", HOME + "/app")
        for value in disk.default_roots().values():
            for path in value if isinstance(value, list) else [value]:
                self.assertFalse(path and path.startswith(self.share))

    def test_the_home_folder_goes_back_after_a_broken_log(self):
        def broken(path, parent):
            self.assertEqual(winsupport.expanduser("~/x"), "/home/me/x")
            raise ValueError("broken")
        with self.assertRaises(ValueError):
            wsl.reader(broken)(self.disk(HOME + "/.claude/projects/slug/s1.jsonl"), None)
        self.assertIsNone(winsupport.HOME.get())

    def test_the_paths_command_shows_them_as_text_but_not_to_the_app(self):
        self.claude("s1", HOME + "/app")
        with mock.patch.object(cli, "load_config"):
            for args, shown in ((["paths"], True), (["paths", "--json"], False)):
                out = io.StringIO()
                with contextlib.redirect_stdout(out):
                    cli.main(args)
                self.assertEqual("projects" in out.getvalue(), shown, args)


class RewriteTest(WslCase):
    def test_paths(self):
        distro = wsl.distros()[0]
        for path, expected in ((HOME + "/app", INSIDE + HOME + "/app"), ("/mnt/c/code/App", "C:\\code\\App"),
                               ("/mnt/d", "D:\\"), ("/mnt/data/x", INSIDE + "/mnt/data/x"), ("C:\\x", "C:\\x"),
                               (INSIDE + "/x", INSIDE + "/x"), ("\\\\d+\\s", None), ("//server/share", None), (None, None), ("", "")):
            self.assertEqual(wsl.rewrite(path, distro), expected)

    def test_every_path_of_a_session(self):
        def parse(path, parent):
            session = Session(id="s", agent="claude", file=path, cwd=HOME + "/a", cwd_counts={HOME + "/a": 2, "/mnt/c/b": 1},
                              tool_paths=[[HOME + "/a/x", "\\\\w+\\s", "/mnt/c/b/y"], ["\\\\n\\t"]], remote_hints={HOME + "/a": "url"})
            session.messages.append(Message(ts=1.0, model="m", cwd="/mnt/c/b"))
            return session
        s = wsl.reader(parse)(self.disk(HOME + "/.claude/projects/slug/s.jsonl"), None)
        self.assertEqual((s.cwd, s.messages[0].cwd), (INSIDE + HOME + "/a", "C:\\b"))
        self.assertEqual(s.tool_paths, [[INSIDE + HOME + "/a/x", "C:\\b\\y"]])
        self.assertEqual((s.cwd_counts, s.remote_hints), ({INSIDE + HOME + "/a": 2, "C:\\b": 1}, {INSIDE + HOME + "/a": "url"}))
        other = os.path.join(self.tmp, "elsewhere.jsonl")
        self.assertEqual(wsl.reader(parse)(other, None).cwd, HOME + "/a")

    def test_a_worktree_on_a_windows_drive_made_by_git_inside_wsl(self):
        self.assertEqual(wsl.beside("C:\\code\\fix", "/mnt/c/code/app/.git/worktrees/fix"), "C:\\code\\app\\.git\\worktrees\\fix")
        self.assertEqual(wsl.beside("C:\\code\\fix", "/home/me/app/.git"), "/home/me/app/.git")
        self.assertEqual(wsl.beside("/Users/me/fix", "/mnt/c/x"), "/mnt/c/x")
        self.turn(False)
        self.assertEqual(wsl.beside("C:\\code\\fix", "/mnt/c/x"), "/mnt/c/x")


class DistributionTest(WslCase):
    def test_wsl_conf_can_name_the_user_and_the_drives(self):
        self.write("/etc/wsl.conf", "[automount]\nroot = /win/  # drives\n[user]\ndefault=root\n")
        wsl._seen = None
        distro = wsl.distros()[0]
        self.assertEqual((distro.home, distro.mounts), ("/root", "/win/"))
        self.assertEqual(wsl.rewrite("/win/c/x", distro), "C:\\x")

    def test_other_users_are_not_read(self):
        self.claude("s1", HOME + "/app")
        self.write("/home/other/.claude/projects/slug/s2.jsonl", "{}\n")
        self.assertEqual(wsl.roots("claude"), [self.disk(HOME + "/.claude/projects")])

    def test_wsl_1_is_read_from_its_folder_without_asking_what_runs(self):
        image = self.registered[0][1]
        self.claude("s1", HOME + "/app")
        shutil.move(self.root, os.path.join(image, "rootfs"))
        self.stop()
        self.asked.clear()
        self.assertEqual(self.where(self.export()), {"s1": INSIDE + HOME + "/app"})
        self.assertEqual(self.asked, [])
        path = os.path.join(image, "rootfs", "home", "me", ".claude", "projects", "slug", "s1.jsonl")
        with mock.patch.object(winsupport, "is_windows", lambda: True):
            self.assertEqual(wsl.log_state(path), wsl.HERE)
            self.turn(False)
            self.assertEqual(wsl.log_state(path), wsl.OFF)
            self.assertIsNone(wsl.log_state(os.path.join(self.tmp, "rootfs", "x.jsonl")))


class RunningTest(unittest.TestCase):
    def ask(self, out):
        with mock.patch.object(wsl.subprocess, "run", return_value=mock.Mock(stdout=out)):
            return wsl._running()

    def test_output_of_wsl_exe(self):
        self.assertEqual(self.ask("Ubuntu-24.04\r\nDebian\r\n".encode("utf-16-le")), {"ubuntu-24.04", "debian"})
        self.assertEqual(self.ask(b"Ubuntu\r\n"), {"ubuntu"})
        self.assertNotIn("ubuntu", self.ask("Es werden keine Distributionen ausgeführt.\r\n".encode("utf-16-le")))
        self.assertEqual(self.ask(b""), set())

    def test_no_answer_means_nothing_runs(self):
        with mock.patch.object(wsl.subprocess, "run", side_effect=wsl.subprocess.TimeoutExpired("wsl.exe", 10)):
            self.assertEqual(wsl._running(), set())

    def test_container_engines_are_no_distributions(self):
        for name in ("docker-desktop", "docker-desktop-data", "rancher-desktop", "podman-machine-default"):
            self.assertTrue(wsl._ENGINES.match(name))
        self.assertFalse(wsl._ENGINES.match("Ubuntu-24.04"))


class FolderTableTest(unittest.TestCase):
    def test_it_agrees_with_what_each_agent_uses_on_linux(self):
        home = tempfile.mkdtemp(prefix="kanjo-wsl-home-")
        self.addCleanup(shutil.rmtree, home, True)
        env = {key: value for key, value in os.environ.items() if key in ("SystemRoot", "TEMP", "TMP", "PATH")}
        env.update({"HOME": home, "USERPROFILE": home})
        with mock.patch.dict(os.environ, env, clear=True), mock.patch.object(winsupport, "is_windows", lambda: False):
            for agent, entries in wsl.FOLDERS.items():
                known = {path for entry in entries for path in ((entry,) if isinstance(entry, str) else entry)}
                for root in SOURCES[agent].roots():
                    relative = os.path.relpath(root, home).replace(os.sep, "/")
                    if not relative.startswith("Library/"):
                        self.assertIn(relative, known, agent)


if __name__ == "__main__":
    unittest.main()
