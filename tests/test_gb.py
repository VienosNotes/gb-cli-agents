"""Black-box tests. No external GitBucket, tokens or repositories needed."""
import json
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, HTTPServer

GB = Path(os.environ.get("GB_TEST_BINARY", Path(__file__).resolve().parents[1] /
                         "src/bin/Debug/net10.0/gb")).resolve()
PREFIX = "/gitbucket/api/v3/repos/team/app/"


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        data = self.rfile.read(int(self.headers.get("Content-Length", 0)))
        self.server.calls.append((self.command, self.path.removeprefix(PREFIX),
                                  self.headers.get("Authorization"), json.loads(data) if data else None))
        code, reply = self.server.queue.pop(0) if self.server.queue else (500, None)
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        if code == 302:
            self.send_header("Location", "/unexpected")
        self.end_headers()
        if reply is not None:
            self.wfile.write(json.dumps(reply).encode())

    do_POST = do_PATCH = do_DELETE = do_GET

    def log_message(self, *args):
        pass


@unittest.skipUnless(os.name == "posix", "Temporary HOME and POSIX permission checks require Linux, WSL or macOS")
class Tests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.http = HTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=cls.http.serve_forever, daemon=True).start()
        cls.addClassCleanup(cls.http.server_close)
        cls.addClassCleanup(cls.http.shutdown)

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name)
        self.url = f"http://127.0.0.1:{self.http.server_port}/gitbucket"
        self.env = dict(os.environ, HOME=tmp.name, GB_HOST=self.url, GB_TOKEN="secret",
                        GITBUCKET_REPO="team/app", GIT_CONFIG_NOSYSTEM="1")
        self.http.calls = []
        self.http.queue = []
        self.item = dict(number=3, title="検証", state="open", body="body", html_url="web")

    def reply(self, *values):
        self.http.queue += [(200, value) for value in values]

    def cli(self, *args, stdin="", code=0, warning=None, failure_stdout=""):
        result = subprocess.run([GB, *args], env=self.env, cwd=self.home, input=stdin,
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, code, (args, result.stderr, self.http.calls))
        self.assertNotIn("secret", result.stdout + result.stderr)
        if code:
            self.assertEqual(result.stdout, failure_stdout)
            return result.stderr
        if warning:
            self.assertIn(warning, result.stderr)
        else:
            self.assertFalse(result.stderr, result.stderr)
        return result.stdout

    def git(self, *args):
        return subprocess.check_output(["git", *args], env=self.env, cwd=self.home,
                                       stderr=subprocess.PIPE, text=True).strip()

    def init(self):
        self.git("init", "-b", "main")
        self.git("config", "--global", "user.name", "tester")
        self.git("config", "--global", "user.email", "test@example.org")

    def test_version(self):
        del self.env["GB_HOST"]
        self.env["PATH"] = ""
        version = self.cli("--version")
        self.assertEqual(self.cli("-v"), version)
        self.assertRegex(version, r"^gb v1\.0 \((?:[0-9a-f]{40}|[0-9a-f]{64}|unknown commit)\)\n$")
        self.assertIn("--version", self.cli("--help"))
        self.assertFalse(self.http.calls)

    def test_repo_list_view(self):
        repo = dict(name="app", full_name="team/app", description="説明", private=True,
                    default_branch="main", html_url="web", clone_url="git")
        self.reply({"login": "team"}, [repo, dict(repo, name="other")], [repo], repo, repo, repo)
        fields = "name,nameWithOwner,description,isPrivate,defaultBranchRef,url,cloneUrl"
        row = dict(name="app", nameWithOwner="team/app", description="説明", isPrivate=True,
                   defaultBranchRef="main", url="web", cloneUrl="git")
        self.assertEqual(json.loads(self.cli("repo", "list", "-L", "1", "--json", fields)), [row])
        self.assertEqual(self.http.calls, [
            ("GET", "/gitbucket/api/v3/user", "token secret", None),
            ("GET", "/gitbucket/api/v3/users/team/repos", "token secret", None)])
        self.assertIn("team/app", self.cli("repo", "list", "team"))
        self.assertEqual(self.http.calls[-1][1], "/gitbucket/api/v3/users/team/repos")
        self.assertEqual(json.loads(self.cli("repo", "view", "--json", fields)), row)
        self.env["GITBUCKET_REPO"] = "other/project"
        self.assertIn("private", self.cli("repo", "view", "team/app"))
        self.init()
        self.git("remote", "add", "origin", self.url+"/git/team/app.git")
        del self.env["GITBUCKET_REPO"]
        self.assertIn("main", self.cli("repo", "view"))
        self.assertEqual([c[1] for c in self.http.calls[-3:]], ["/gitbucket/api/v3/repos/team/app"]*3)
        self.cli("repo", "view", "../app", code=2)
        self.cli("repo", "list", "team/app", code=2)
        del self.env["GB_TOKEN"]
        self.cli("repo", "list", code=4)
        self.reply([])
        self.assertEqual(self.cli("repo", "list", "team", "--json", "name").strip(), "[]")

    def test_repo_list_owner_lookup_failure(self):
        self.http.queue.append((401, {}))
        self.cli("repo", "list", code=4)
        self.reply({})
        self.cli("repo", "list", code=1)
        self.assertEqual([call[1] for call in self.http.calls], ["/gitbucket/api/v3/user"] * 2)

    def test_repo_source_push(self):
        self.init()
        src = "existing project"
        self.git("init", "-b", "feature/demo", src)
        self.git("-C", src, "commit", "--allow-empty", "-m", "initial")
        self.git("-C", src, "branch", "other")
        self.git("-C", src, "tag", "-a", "v1", "-m", "test")
        self.git("-C", src, "config", "push.followTags", "true")
        self.git("-C", src, "remote", "add", "origin", "existing")
        remote = self.home / "target.git"
        self.git("init", "--bare", str(remote))
        url = self.url + "/git/alice/app.git"
        self.git("config", "--global", f"url.{remote.as_uri()}.insteadOf", url)
        self.env["GIT_ALLOW_PROTOCOL"] = "file"
        self.reply({"login": "alice"}, {"full_name": "alice/app", "html_url": "web"})
        self.cli("repo", "create", "app", "--source="+src, "--remote=bucket", "--push")
        self.assertEqual(self.git("-C", src, "config", "remote.origin.url"), "existing")
        self.assertEqual(self.git("-C", src, "config", "remote.bucket.url"), url)
        self.assertEqual(self.git("-C", str(remote), "show-ref"),
                         self.git("-C", src, "rev-parse", "HEAD")+" refs/heads/feature/demo")
        self.assertFalse(self.http.calls[-1][-1]["auto_init"])

    def test_repo_source_preflight(self):
        self.init()
        (self.home / "sub").mkdir()
        for flags in [("--push",), ("--remote", "test"), ("--source", "sub"),
                      ("--source", "missing"), ("--source=.", "--remote=-bad"),
                      ("--source=.", "--clone"), ("--source=.", "--add-readme"),
                      ("--source=.", "--push")]:
            self.cli("repo", "create", "app", *flags, code=2)
        self.git("commit", "--allow-empty", "-m", "initial")
        self.git("checkout", "--detach")
        self.cli("repo", "create", "app", "--source=.", "--push", code=2)
        self.assertFalse(self.http.calls)
        self.reply({"login": "alice"}, {"full_name": "alice/app", "html_url": "web"})
        self.cli("repo", "create", "app", "--source=.")
        self.cli("repo", "create", "different", "--source=.", code=2)
        self.assertEqual(len(self.http.calls), 2)
        self.assertEqual(self.git("remote", "get-url", "origin"), self.url+"/git/alice/app.git")
        self.git("checkout", "main")
        self.env["GIT_ALLOW_PROTOCOL"] = "file"
        self.reply({"login": "alice"}, {"full_name": "alice/new", "html_url": "web"})
        self.assertIn("push failed", self.cli("repo", "create", "new", "--source=.", "--remote=second",
                                               "--push", code=1, failure_stdout="web\n"))
        self.assertEqual(self.git("remote", "get-url", "second"), self.url+"/git/alice/new.git")

    def test_repo_create(self):
        user = {"login": "alice"}
        personal = {"full_name": "alice/tool", "html_url": "web"}
        self.reply(user, personal)
        self.assertEqual(self.cli("repo", "create", "tool").strip(), "web")
        self.assertEqual(self.http.calls, [
            ("GET", "/gitbucket/api/v3/user", "token secret", None),
            ("POST", "/gitbucket/api/v3/user/repos", "token secret",
             dict(name="tool", description="", private=True, auto_init=False))])
        self.reply(user, personal)
        self.cli("repo", "create", "alice/tool", "--private")
        self.assertEqual(self.http.calls[-1][1], "/gitbucket/api/v3/user/repos")
        self.reply(user, {"full_name": "team/c++", "html_url": "team-web"})
        self.cli("repo", "create", "team/c++", "--public", "-d", "説明", "--add-readme")
        self.assertEqual(self.http.calls[-1], ("POST", "/gitbucket/api/v3/orgs/team/repos",
                         "token secret", dict(name="c++", private=False, description="説明", auto_init=True)))
        self.reply(user, {"message": "already exists"})
        self.cli("repo", "create", "tool", "--clone", code=1)
        self.assertFalse((self.home / "tool").exists())

    def test_repo_validation(self):
        for name in ("../app", "owner/..", "repo.git", "app.wiki", "a/b/c", "_bad", "a"*101):
            self.cli("repo", "create", name, code=2)
        self.cli("repo", "create", "tool", "--public", "--private", code=2)
        self.cli("repo", "clone", "app", code=2)
        self.cli("repo", "clone", "https://other.invalid/foo", code=2)
        self.cli("repo", "clone", "team/app", "-R", "other/app", code=2)
        (self.home / "tool").write_text("keep")
        self.cli("repo", "create", "tool", "--clone", code=2)
        self.cli("repo", "clone", "team/app", "tool", code=2)
        self.assertEqual((self.home / "tool").read_text(), "keep")
        del self.env["GB_TOKEN"]
        self.cli("repo", "create", "tool", code=4)
        self.assertFalse(self.http.calls)

    def test_repo_clone(self):
        self.init()
        (self.home / "README.md").write_text("hello")
        self.git("add", "README.md")
        self.git("commit", "-m", "initial")
        remote = self.home / "remote.git"
        self.git("clone", "--bare", ".", str(remote))
        url = self.url + "/git/team/app.git"
        self.git("config", "--global", f"url.{remote.as_uri()}.insteadOf", url)
        self.env["GIT_ALLOW_PROTOCOL"] = "file"
        self.cli("repo", "clone", "team/app", "my checkout")
        self.assertFalse(self.http.calls)
        self.reply({"login": "team"}, {"full_name": "team/app", "html_url": "web"})
        self.cli("repo", "create", "app", "--clone")
        for dest in ("my checkout", "app"):
            self.assertEqual((self.home / dest / "README.md").read_text(), "hello")
            self.assertEqual(self.git("-C", dest, "config", "remote.origin.url"), url)
        self.cli("repo", "clone", "team/app", code=2)
        self.reply({"login": "team"}, {"full_name": "team/missing", "html_url": "web"})
        self.assertIn("Repository created", self.cli("repo", "create", "missing", "--clone",
                                                     code=1, failure_stdout="web\n"))

    def test_list(self):
        self.reply([self.item], [dict(self.item, number=4)])
        got = self.cli("-R", "team/app", "issue", "list", "-L", "2", "-l", "a b", "-a", "dev",
                       "-m", "v1", "--json", "number,title,state")
        self.assertEqual(json.loads(got), [dict(number=n, title="検証", state="OPEN") for n in (3, 4)])
        self.assertEqual(self.http.calls[1], ("GET", "issues?state=open&labels=a%20b&assigned=dev&milestone=v1&page=2",
                                              "token secret", None))
        self.reply([])
        self.assertEqual(self.cli("pr", "list", "--json", "title").strip(), "[]")

    def test_anonymous_and_ci(self):
        del self.env["GB_TOKEN"]
        self.reply(self.item)
        self.cli("issue", "view", "3")
        self.assertIsNone(self.http.calls[-1][2])
        self.cli("issue", "create", "-t", "bug", code=4)
        self.env["GB_TOKEN"] = "secret"
        self.cli("auth", "status", "--hostname", "other.example.org", code=2)
        self.assertFalse((self.home / ".gb").exists())
        self.assertEqual(len(self.http.calls), 1)

    def test_ssh_remote_and_empty_result(self):
        self.init()
        self.git("remote", "add", "origin", "git@127.0.0.1:team/app.git")
        del self.env["GITBUCKET_REPO"]
        self.reply([])
        self.cli("issue", "list")
        self.assertTrue(self.http.calls[-1][1].startswith("issues?"))
        self.http.queue.append((200, None))
        self.assertIn("unknown", self.cli("pr", "comment", "3", "-b", "test", code=1))
        self.assertEqual(len(self.http.calls), 2)

    def test_comments(self):
        self.reply(self.item, [dict(body="hi", user={"login": "dev"})], self.item)
        result = self.cli("pr", "view", "3", "--json", "comments")
        self.assertEqual(json.loads(result)["comments"][0]["author"], "dev")
        self.assertEqual(self.http.calls[1][1], "issues/3/comments")
        self.cli("issue", "view", "3")
        self.assertEqual(len(self.http.calls), 3)
        self.reply(self.item, self.item)
        self.cli("pr", "comment", "3", "-F", "-", stdin="本文\n")
        self.assertEqual(self.http.calls[-1][-1], {"body": "本文\n"})
        self.cli("issue", "comment", "3", "-b", "text")

    def test_create(self):
        self.reply([{"name": "bug"}], [{"title": "v1", "number": 9}], self.item)
        self.assertEqual(self.cli("issue", "create", "-l", "bug", "-t", "fix", "-m", "v1",
                                  "-a", "dev").strip(), "web")
        self.assertEqual(self.http.calls[-1][-1], dict(labels=["bug"], milestone=9, title="fix",
                                                       assignees=["dev"], body=""))
        self.reply([])
        self.cli("issue", "create", "-t", "test", "-m", "missing", code=2)
        self.assertEqual(self.http.calls[-1][0], "GET")
        (self.home / "body").write_text("詳細")
        self.reply(self.item, self.item, self.item, dict(merged=True))
        self.cli("pr", "create", "-B", "main", "-H", "fix", "-t", "bug", "-F", "body")
        self.assertEqual(self.http.calls[-1][-1], dict(title="bug", base="main", head="fix", body="詳細"))
        self.cli("pr", "edit", "3", "-t", "fix")
        self.assertEqual(self.http.calls[-1][-1], {"title": "fix"})
        self.cli("pr", "close", "3")
        self.assertEqual(self.http.calls[-1][-1], {"state": "closed"})
        self.cli("pr", "reopen", "3", code=2)

    def test_pr_create_response(self):
        args = ("pr", "create", "-B", "main", "-H", "fix", "-t", "test")
        for response in (self.item, json.dumps(self.item)):
            self.reply(response)
            self.assertEqual(self.cli(*args).strip(), "web")
        for response in ("invalid", "null", "[]", {}, {"html_url": 123}):
            self.reply(response)
            self.assertIn("check GitBucket before retrying", self.cli(*args, code=1))
        self.assertEqual(len(self.http.calls), 7)
        self.assertTrue(all(call[:2] == ("POST", "pulls") for call in self.http.calls))

    def test_state_and_labels(self):
        self.reply({}, self.item, {}, self.item)
        self.assertIn("Comment posted", self.cli("issue", "close", "3", "-c", "done", code=1))
        self.assertEqual(self.http.calls[0][1], "issues/3/comments?action=close")
        self.cli("issue", "reopen", "3", "-c", "again")
        labels = [{"name": "bug"}]
        self.reply(labels, labels, labels, [{"name": "existing"}, *labels], [])
        self.assertIn("bug", self.cli("label", "list"))
        self.cli("issue", "edit", "3", "--add-label", "bug")
        self.assertEqual(self.http.calls[-2], ("POST", "issues/3/labels", "token secret", {"labels": ["bug"]}))
        self.assertEqual(self.http.calls[-1][:2], ("GET", "issues/3/labels"))
        self.cli("issue", "edit", "3", "--remove-label", "bug")
        self.assertEqual(self.http.calls[-1][:2], ("DELETE", "issues/3/labels/bug"))
        self.reply(labels, [], [{"name": "existing"}])
        self.assertIn("not present", self.cli("issue", "edit", "3", "--add-label", "bug", code=1))
        self.reply(labels, labels)
        self.http.queue.append((500, {}))
        self.assertIn("could not verify", self.cli("issue", "edit", "3", "--add-label", "bug", code=1))

    def test_milestones(self):
        m = dict(self.item, title="v1", description="unchanged", due_on="2027-01-01T00:00:00Z")
        self.reply(m, [m], m, m, m)
        self.cli("milestone", "create", "-t", "v1", "--due-on", "2027-01-01")
        self.assertEqual(self.http.calls[-1][-1]["due_on"], m["due_on"])
        self.cli("milestone", "list")
        self.cli("milestone", "view", "3")
        self.cli("milestone", "close", "3")
        self.assertEqual(self.http.calls[-1][-1], dict(title="v1", description="unchanged",
                                                      due_on=m["due_on"], state="closed"))
        self.reply(dict(m, state="closed"), m, dict(m, state="closed"), m)
        self.cli("milestone", "edit", "3", "-t", "v2")
        self.assertEqual(self.http.calls[-1][-1]["state"], "closed")
        self.cli("milestone", "reopen", "3")
        self.assertEqual(self.http.calls[-1][-1]["state"], "open")

    def test_tags(self):
        tag = {"ref": "refs/tags/a/b", "object": {"sha": "a"*40}}
        self.reply([tag], tag, tag)
        self.assertIn("a/b", self.cli("tag", "list"))
        self.cli("tag", "view", "a/b")
        self.assertEqual(self.http.calls[-1][1], "git/ref/tags/a/b")
        self.cli("tag", "create", "a/b", "--target", "a"*40)
        self.assertEqual(self.http.calls[-1][-1], {"ref": "refs/tags/a/b", "sha": "a"*40})

    def test_errors(self):
        self.cli("issue", "comment", "3", "-b", "", code=2)
        self.cli("pr", "create", "-t", "x", code=2)
        self.cli("issue", "list", "--json", "unknown", code=2)
        self.cli("issue", "list", "--jq", ".", code=2)
        self.assertFalse(self.http.calls)
        for status, code in [(401, 4), (302, 1), (500, 1)]:
            self.http.queue.append((status, "secret"))
            self.cli("issue", "list", code=code)
        self.assertEqual(len(self.http.calls), 3)
        del self.env["GB_HOST"]
        self.cli("issue", "list", code=2)

    def interactive_login(self, steps, code):
        import pty
        import select
        import time
        master, slave = pty.openpty()
        try:
            with subprocess.Popen([GB, "auth", "login"], cwd=self.home, env=self.env,
                                  stdin=slave, stdout=slave, stderr=slave) as proc:
                output = b""
                try:
                    for expected, answer in steps:
                        start = len(output)
                        deadline = time.monotonic() + 5
                        while expected.encode() not in output[start:]:
                            if not select.select([master], [], [], max(0, deadline-time.monotonic()))[0]:
                                self.fail((expected, output))
                            output += os.read(master, 4096)
                        os.write(master, answer.encode() + b"\r")
                    self.assertEqual(proc.wait(timeout=5), code, output)
                    while select.select([master], [], [], 0)[0]:
                        output += os.read(master, 4096)
                finally:
                    if proc.poll() is None:
                        proc.kill()
                self.assertNotIn(b"secret", output)
                return output.decode()
        finally:
            os.close(slave)
            os.close(master)

    def test_login_origin(self):
        self.init()
        del self.env["GB_HOST"], self.env["GB_TOKEN"]
        url = "http://git.example.invalid:8080/context/gitbucket"
        self.env.update(http_proxy=self.url.split("/gitbucket")[0], no_proxy="", NO_PROXY="")
        self.git("remote", "add", "origin", url+"/git/team/app.git")
        self.assertIn("GB_HOST", self.cli("auth", "login", "--with-token", "--allow-http",
                                          stdin="secret", code=2))
        self.cli("auth", "login", code=2)
        self.assertFalse(self.http.calls)
        output = self.interactive_login([("[Y/n]", ""), ("[y/N]", "")], 2)
        self.assertIn(url, output)
        self.assertNotIn("Personal access token", output)
        self.assertFalse(self.http.calls)
        self.reply({"login": "alice"})
        self.interactive_login([("[Y/n]", "y"), ("[y/N]", "yes"),
                                ("Personal access token:", "secret")], 0)
        self.assertEqual(self.http.calls, [("GET", url+"/api/v3/user", "token secret", None)])
        self.cli("auth", "logout")
        self.git("remote", "set-url", "origin", "https://git.example.invalid/git/team/app.git")
        self.env.update(no_proxy="127.0.0.1", NO_PROXY="127.0.0.1")
        self.reply({"login": "alice"})
        output = self.interactive_login([("[Y/n]", "n"), ("GitBucket URL:", self.url),
                                         ("Personal access token:", "secret")], 0)
        self.assertIn("origin: https://git.example.invalid\n", output.replace("\r", ""))
        self.assertEqual(self.http.calls[-1][1], "/gitbucket/api/v3/user")

    def test_login_fallback(self):
        self.init()
        del self.env["GB_HOST"], self.env["GB_TOKEN"]
        self.git("remote", "add", "origin", "git@example.invalid:team/app.git")
        for url in ("git@example.invalid:team/app.git", "https://example.invalid/team/app.git",
                    "https://secret@example.invalid/git/team/app.git",
                    "https://example.invalid/git/team/app.git?token=secret"):
            self.git("remote", "set-url", "origin", url)
            self.assertNotIn("[Y/n]", self.interactive_login([("GitBucket URL:", "")], 2))
        self.git("remote", "set-url", "origin", self.url+"/git/team/app.git")
        self.git("remote", "set-url", "--add", "origin", self.url+"/git/team/other.git")
        self.assertNotIn("[Y/n]", self.interactive_login([("GitBucket URL:", "")], 2))
        self.assertFalse(self.http.calls)

    def test_http_opt_in(self):
        # Route a non-loopback URL to the local mock without external DNS or traffic.
        url = "http://git.example.invalid:8080/gitbucket"
        self.env.update(GB_HOST=url, http_proxy=self.url.split("/gitbucket")[0],
                        no_proxy="", NO_PROXY="")
        self.cli("auth", "status", code=2)
        del self.env["GB_TOKEN"]
        login = ("auth", "login", "--url", url, "--with-token")
        self.assertIn("--allow-http", self.cli(*login, stdin="secret", code=2))
        self.cli(*login, "--allow-http", "--help")
        self.cli("auth", "login", "--url", url+"?x=1", "--allow-http", "--with-token",
                 stdin="secret", code=2)
        self.assertFalse(self.http.calls)
        self.reply({"login": "alice"}, {"login": "alice"})
        self.cli(*login, "--allow-http", stdin="secret", warning="unencrypted")
        self.assertIn("alice", self.cli("auth", "status"))
        self.cli(*login, stdin="secret", code=2)
        self.env["GB_TOKEN"] = "secret"
        self.cli("auth", "status", code=2)
        del self.env["GB_TOKEN"]
        self.env["GB_HOST"] = url+"/other"
        self.cli("auth", "status", code=2)
        self.env["GB_HOST"] = url
        self.cli("auth", "logout")
        self.cli("auth", "status", code=2)
        self.assertEqual(self.http.calls, [("GET", url+"/api/v3/user", "token secret", None)] * 2)

    def test_login(self):
        del self.env["GB_TOKEN"]
        del self.env["GB_HOST"]
        self.reply({"login": "alice"})
        self.cli("auth", "login", "--url", self.url, "--with-token", stdin="secret\n")
        path = self.home / ".gb/credential"
        self.assertEqual(stat.S_IMODE(path.stat().st_mode), 0o600)
        self.assertEqual(stat.S_IMODE(path.parent.stat().st_mode), 0o700)
        self.reply({"login": "alice"})
        self.assertIn("alice", self.cli("auth", "status"))
        self.assertEqual(self.http.calls[-1][2], "token secret")
        self.http.queue.append((401, {}))
        self.cli("auth", "login", "--url", self.url, "--with-token", stdin="invalid", code=4)
        self.assertIn("secret", path.read_text())
        path.chmod(0o644)
        self.cli("auth", "status", code=2)
        path.chmod(0o600)
        self.init()
        self.git("remote", "add", "origin", self.url+"/git/team/app.git")
        del self.env["GITBUCKET_REPO"]
        self.reply(self.item)
        self.cli("issue", "view", "3")
        self.assertEqual(self.http.calls[-1][1], "issues/3")
        self.git("remote", "set-url", "origin", "git@example.org:team/app.git")
        self.cli("issue", "view", "3", code=2)
        self.env["GB_HOST"] = self.url
        self.cli("auth", "logout")
        self.assertFalse(path.exists())
        path.symlink_to(self.home/"absent")
        self.cli("auth", "status", code=2)

    def test_diff(self):
        self.init()
        self.git("commit", "--allow-empty", "-m", "base")
        base = self.git("rev-parse", "HEAD")
        (self.home / "test").write_text("hello\n")
        self.git("add", "test")
        self.git("commit", "-m", "change")
        pr = dict(base={"sha": base}, head={"sha": self.git("rev-parse", "HEAD")})
        self.reply(pr, pr)
        self.assertEqual(self.cli("pr", "diff", "3", "--name-only"), "test\n")
        self.assertIn("+hello", self.cli("pr", "diff", "3"))

    def test_wiki(self):
        self.init()
        (self.home / "Home.md").write_text("before")
        self.git("add", "Home.md")
        self.git("commit", "-m", "initial")
        remote = self.home / "app.wiki.git"
        self.git("clone", "--bare", ".", str(remote))
        self.git("config", "--global", f"url.{remote.as_uri()}.insteadOf", self.url+"/git/team/app.wiki.git")
        self.assertIn("Home", self.cli("wiki", "list"))
        self.cli("wiki", "put", "Home", "-m", "test", "-b", "after")
        self.assertEqual(self.cli("wiki", "view", "Home"), "after")
        self.cli("wiki", "view", "../file", code=2)


if __name__ == "__main__":
    unittest.main()
