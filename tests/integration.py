"""End-to-end app-server exercise using synthetic turns and a loopback-only provider."""

import http.server
import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

root = Path(__file__).resolve().parents[1]
dist = root / "dist"
if not __debug__:
    raise RuntimeError("Run tests without -O")
if not (dist / "runtime.txt").exists():
    raise RuntimeError("Run build.ps1 -Test before the loopback test")
temp = Path(tempfile.mkdtemp(dir=dist, prefix="case-"))
home = temp / "home"
home.mkdir()
legacy = "--legacy" in sys.argv[1:]
live = home / ("context-switch" if legacy else "context-toggle") / "live"
binary = dist
if legacy:
    binary = home / "context-switch/bin"
    binary.mkdir(parents=True)
    for name in ("ContextSwitch.exe", "UITest.exe", "runtime.txt"):
        shutil.copyfile(dist / name, binary / name)
    print("Testing a pre-release installation path")
catalog = json.loads((root / "tests/models.json").read_bytes())
catalog["models"][0].update(
    context_window=272000,
    max_context_window=872000,
    effective_context_window_percent=95,
)
(home / "model.json").write_text(json.dumps(catalog))
(home / "models_cache.json").write_text(json.dumps(catalog))
calls = []
during_turn = False
large = False
queued_click = None
hold_response = threading.Event()
hold_response.set()
completed = []
unloaded = []
last_inputs = []


class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(*args):
        pass

    def do_POST(self):
        data = self.rfile.read(int(self.headers["Content-Length"]))
        body = json.loads(data)
        calls.append([("sample" + str(i)) in str(body.get("input")) for i in range(5)])
        user_inputs = [r for r in body.get("input", []) if r.get("role") == "user"]
        last_inputs.append(str(user_inputs[-1]) if user_inputs else "")
        assert hold_response.wait(timeout=10)
        global queued_click
        if during_turn:
            queued_click = click("on")
            time.sleep(0.55)
            assert state()["running"] and state()["request"] != queued_click
        idx = str(len(calls))
        item = dict(
            type="message",
            id="msg_" + idx,
            role="assistant",
            status="completed",
            phase="final",
            content=[dict(type="output_text", text="OK", annotations=[])],
        )
        usage = dict(
            input_tokens=250000 if large else 11000,
            input_tokens_details=dict(cached_tokens=0),
            output_tokens=10,
            output_tokens_details=dict(reasoning_tokens=0),
            total_tokens=250010 if large else 11010,
        )
        events = [
            dict(
                type="response.created",
                response=dict(
                    id="res_" + idx, object="response", status="in_progress", output=[]
                ),
            ),
            dict(type="response.output_item.added", output_index=0, item=item),
            dict(type="response.output_item.done", output_index=0, item=item),
            dict(
                type="response.completed",
                response=dict(
                    id="res_" + idx,
                    object="response",
                    status="completed",
                    output=[item],
                    usage=usage,
                ),
            ),
        ]
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        for event in events:
            self.wfile.write(
                (
                    "event: " + event["type"] + "\ndata: " + json.dumps(event) + "\n\n"
                ).encode()
            )


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()
(home / "config.toml").write_text(f"""model="context-fixture"
model_provider="fixture"
model_catalog_json={json.dumps(str(home / "model.json"))}
[features]
plugins=false
[analytics]
enabled=false
[model_providers.fixture]
name="Loopback test"
base_url="http://127.0.0.1:{server.server_port}/v1"
wire_api="responses"
requires_openai_auth=false
supports_websockets=false
""")
env = {
    k: v
    for k, v in os.environ.items()
    if k.upper()
    in (
        "PATH",
        "SYSTEMROOT",
        "WINDIR",
        "USERPROFILE",
        "COMSPEC",
        "LOCALAPPDATA",
        "APPDATA",
        "TEMP",
        "TMP",
        "PATHEXT",
        "PROGRAMFILES",
        "SYSTEMDRIVE",
    )
}
env["CODEX_HOME"] = str(home)
command = [str(binary / "ContextSwitch.exe")]
p = subprocess.Popen(
    command
    + [
        "-c",
        "features.code_mode_host=true",
        "app-server",
        "-c",
        "features.prefer_mxc=true",
    ],
    cwd=temp,
    stdin=subprocess.PIPE,
    stdout=subprocess.PIPE,
    env=env,
)
timer = threading.Timer(65, p.kill)
timer.start()
seq = 0
windows = []
q = queue.Queue()


def drain():
    for item in p.stdout:
        q.put(item)
    q.put(None)


threading.Thread(target=drain, daemon=True).start()


def get():
    line = q.get(timeout=12)
    if not line:
        raise RuntimeError("closed")
    v = json.loads(line)
    name = v.get("method")
    if name == "thread/tokenUsage/updated":
        windows.append(v["params"]["tokenUsage"]["modelContextWindow"])
    if name == "turn/completed":
        completed.append(v["params"]["turn"]["status"])
    if name == "thread/closed" or (
        name == "thread/status/changed" and v["params"]["status"]["type"] == "notLoaded"
    ):
        unloaded.append(v["params"]["threadId"])
    if name == "error":
        print(v["params"]["error"]["message"][:140])
    if name and v.get("id") is not None:
        raise RuntimeError(name)
    return v


def send(method, **params):
    global seq
    seq += 1
    m = dict(method=method, params=params)
    if method != "initialized":
        m["id"] = seq
    p.stdin.write(json.dumps(m).encode() + b"\n")
    p.stdin.flush()
    if "id" not in m:
        return
    while True:
        v = get()
        if v.get("id") != seq:
            continue
        if "error" in v:
            raise RuntimeError(v["error"])
        return v["result"]


def turn(i):
    t = send(
        "turn/start",
        threadId=tid,
        input=[dict(type="text", text="sample" + str(i))],
        effort="low",
    )
    while True:
        v = get()
        if (
            v.get("method") == "turn/completed"
            and v["params"]["turn"]["id"] == t["turn"]["id"]
        ):
            assert (
                v["params"]["threadId"] == tid
                and v["params"]["turn"]["status"] == "completed"
            ), v["params"]["turn"].get("error")
            break
    print("PASS turn", i, "effective window", windows[-1], flush=True)
    time.sleep(0.16)


def state():
    return json.loads((live / f"{tid}.json").read_bytes())


def click(mode):
    subprocess.run([str(binary / "UITest.exe"), tid], env=env, check=True, timeout=8)
    data = json.loads((live / f"{tid}.request").read_bytes())
    assert data["action"] == mode and data["source"] == "panel"
    return data["request"]


def wait_for(request, phase="awaiting_readback"):
    for attempt in range(150):
        d = state()
        if d["request"] == request and d["phase"] == phase:
            return
        time.sleep(0.06)
    raise AssertionError(d)


def start():
    return send(
        "thread/start",
        model="context-fixture",
        cwd=str(temp),
        ephemeral=False,
        approvalPolicy="on-request",
        permissions=":workspace",
        baseInstructions="Synthetic test",
        developerInstructions="Local test",
    )["thread"]["id"]


def skill(mode):
    path = (
        root / "plugins/context-switch/skills/context-switch/scripts/context_switch.py"
    )
    return json.loads(
        subprocess.check_output(
            [sys.executable, str(path), mode], env=dict(env, CODEX_THREAD_ID=tid)
        )
    )["chat"]


try:
    send(
        "initialize",
        clientInfo=dict(name="local_context_test", version="1"),
        capabilities=dict(experimentalApi=True),
    )
    send("initialized")
    tid = start()
    turn(0)
    assert windows[-1] == 258400
    send("thread/unsubscribe", threadId=tid)
    send(
        "thread/resume",
        threadId=tid,
        excludeTurns=True,
        permissions=":workspace",
        approvalPolicy="on-request",
    )
    time.sleep(0.4)
    # Desktop can register the test project while opening a thread. Take the
    # baseline after startup and before the first context change.
    original = (home / "config.toml").read_bytes()
    # Three idle clicks before another model turn, including a reversal.
    n = len(calls)
    for action in ("on", "off", "on"):
        wait_for(click(action))
    assert len(calls) == n and state()["phase"] == "awaiting_readback"
    turn(1)
    assert windows[-1] == 828400 and skill("status")["phase"] == "verified"
    wait_for(click("off"))
    turn(2)
    assert windows[-1] == 258400 and all(calls[-1][:3])
    during_turn = True
    turn(3)
    during_turn = False
    assert queued_click and windows[-1] == 258400
    wait_for(queued_click)
    turn(4)
    assert windows[-1] == 828400 and all(calls[-1])
    before = send("thread/resume", threadId=tid, excludeTurns=True)
    assert (
        before["activePermissionProfile"]["id"] == ":workspace"
        and before["approvalPolicy"] == "on-request"
    )
    primary = tid
    tid = start()
    turn(0)
    assert windows[-1] == 258400
    assert skill("on")["phase"] in ["queued", "applying", "awaiting_readback"]
    wait_for(json.loads((live / f"{tid}.request").read_bytes())["request"])
    turn(1)
    assert windows[-1] == 828400
    wait_for(click("off"))
    turn(2)
    assert windows[-1] == 258400
    tid = primary
    large = True
    turn(5)
    assert windows[-1] == 828400
    wait_for(click("off"), "insufficient_space")
    turn(6)
    assert windows[-1] == 828400 and len(calls) == 10
    # Exercise the runtime's real queue. It starts queued submissions itself.
    # A context change must neither detach in the handoff nor synthesize input.
    large = False
    tid = start()
    turn(0)
    unloaded.clear()
    base = len(completed)
    n = len(calls)
    hold_response.clear()
    send(
        "turn/start",
        threadId=tid,
        input=[dict(type="text", text="sample1")],
        effort="low",
    )
    for i in (2, 3):
        send(
            "thread/queue/add",
            threadId=tid,
            clientUserMessageId=f"synthetic-{i}",
            input=[dict(type="text", text=f"sample{i}")],
        )
    assert len(send("thread/queue/list", threadId=tid)["data"]) == 2
    pending = click("on")
    assert state()["running"] and state()["request"] != pending
    hold_response.set()
    while len(completed) < base + 3:
        get()
    assert completed[base:] == ["completed"] * 3
    assert len(calls) == n + 3 and not send("thread/queue/list", threadId=tid)["data"]
    assert all(f"sample{i + 1}" in text for i, text in enumerate(last_inputs[n:]))
    wait_for(pending)
    turn(4)
    assert windows[-1] == 828400 and all(calls[-1])
    # A normal send directly after a click must not be lost or reordered.
    click("off")
    turn(5)
    assert (
        len(calls) == n + 5 and windows[-1] == 258400 and "sample5" in last_inputs[-1]
    )
    assert not unloaded, unloaded
    print(
        "PASS two native queued submissions, FIFO, no transient unload, immediate send"
    )
    assert (home / "config.toml").read_bytes() == original
    assert not any(b"sample" in f.read_bytes() for f in live.glob("*"))
    print(
        "PASS idle reversal, busy click, readback, skill, isolation, history, shrink guard, settings"
    )
finally:
    hold_response.set()
    p.stdin.close()
    try:
        p.wait(5)
    except subprocess.TimeoutExpired:
        p.kill()
        p.wait()
    timer.cancel()
    server.shutdown()
    server.server_close()
