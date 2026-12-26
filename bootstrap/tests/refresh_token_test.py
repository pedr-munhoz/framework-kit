"""Runs refresh-agent-token against a local stand-in for GitHub. Usage: refresh_token_test.py SCRIPT KEY"""
import base64, http.server, json, os, pathlib, stat, subprocess, sys, tempfile, threading

script, key = sys.argv[1:]
work = pathlib.Path(tempfile.mkdtemp())
seen, status = [], {"token": 201}


def unb64(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


class GitHub(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def answer(self, code, body):
        self.send_response(code)
        self.end_headers()
        self.wfile.write(json.dumps(body).encode())

    def do_GET(self):
        seen.append((self.path, self.headers.get("Authorization"), None))
        self.answer(200, {"/repos/dev/project/installation": {"id": 7}, "/app": {"slug": "ai-agent-dev"},
                          "/users/ai-agent-dev%5Bbot%5D": {"id": 99}}[self.path])

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        seen.append((self.path, self.headers.get("Authorization"), body))
        self.answer(status["token"], {"token": "ghs_secret", "expires_at": "2027-01-01T00:00:00Z", "message": "no"})


server = http.server.HTTPServer(("127.0.0.1", 0), GitHub)
threading.Thread(target=server.serve_forever, daemon=True).start()
config, out = work / "agent.json", work / "token"
config.write_text(json.dumps({"api": f"http://127.0.0.1:{server.server_port}", "repo": "dev/project", "app_id": 42,
                              "private_key": key, "permissions": {"contents": "write"}}))


def run(*args):
    return subprocess.run([sys.executable, "-I", script, "--config", str(config), "--out", str(out), *args],
                          capture_output=True, text=True)


result = run()
assert result.returncode == 0, result.stderr
assert out.read_text() == "ghs_secret\n"
assert stat.S_IMODE(os.stat(out).st_mode) & 0o027 == 0, "others can read the token, or the group can write it"
assert "ghs_secret" not in result.stdout + result.stderr
path, authorization, body = seen[-1]
assert path == "/app/installations/7/access_tokens"
assert body == {"repositories": ["project"], "permissions": {"contents": "write"}}

head, claims, signature = authorization.removeprefix("Bearer ").split(".")
assert json.loads(unb64(claims))["iss"] == "42"
(work / "sig").write_bytes(unb64(signature))
(work / "pub").write_bytes(subprocess.run(["openssl", "pkey", "-in", key, "-pubout"], capture_output=True, check=True).stdout)
subprocess.run(["openssl", "dgst", "-sha256", "-verify", work / "pub", "-signature", work / "sig"],
               input=f"{head}.{claims}".encode(), check=True, stdout=subprocess.DEVNULL)

status["token"] = 422
result = run()
assert result.returncode != 0 and "422" in result.stderr
assert out.read_text() == "ghs_secret\n", "a failed refresh must leave the current token"

result = run("--identity")
assert result.stdout == "ai-agent-dev[bot]\n99+ai-agent-dev[bot]@users.noreply.github.com\n", result.stderr
assert seen[-1][1] is None, "the App's credential must not go to a public endpoint"
print("ok")
