import codecs
import json
import os
import runpy
import subprocess
import sys
import tempfile
from pathlib import Path

script = (
    Path(__file__).resolve().parents[1]
    / "plugins/context-switch/skills/context-switch/scripts/context_switch.py"
)
mod = runpy.run_path(str(script))
edit = mod["edit"]
commit = mod["commit"]
with tempfile.TemporaryDirectory(dir="dist") as d:
    home = Path(d).resolve()
    file = home / "config.toml"

    def run(action, fail=False):
        p = subprocess.run(
            [sys.executable, str(script), action],
            capture_output=True,
            env=dict(os.environ, CODEX_HOME=str(home)),
        )
        if fail:
            assert p.returncode != 0
            return
        assert p.returncode == 0, p.stderr
        return json.loads(p.stdout)

    default = (
        codecs.BOM_UTF8
        + '# 配置\r\nmodel = "test"\r\n[profiles.work]\r\nmodel_context_window = 1234\r\n[plugins.foo]\r\nenabled = true\r\n'.encode()
    )
    file.write_bytes(default)
    assert run("status")["global_mode"] == "default"
    assert list(home.iterdir()) == [file]
    on = run("global-on")
    assert on["global_mode"] == "1M" and Path(on["backup"]).read_bytes() == default
    active = file.read_bytes()
    assert b"\r\n" in active and active.startswith(codecs.BOM_UTF8)
    assert not run("global-on")["global_changed"]
    off = run("global-off")
    assert (
        off["global_mode"] == "default" and Path(off["backup"]).read_bytes() == active
    )
    assert file.read_bytes() == default
    assert not run("global-off")["global_changed"]
    assert len(list((home / "context-switch-backups").glob("*"))) == 2
    file.write_bytes(
        b'"model_context_window" = 10_000 # note\n[abc]\nmodel_context_window = 2'
    )
    assert run("status")["global_mode"] == "custom"
    assert run("global-on")["global_mode"] == "1M"
    assert run("global-off")["global_mode"] == "default"
    assert file.read_bytes() == b"# note\n[abc]\nmodel_context_window = 2"
    try:
        commit(file, default, active)
        assert False
    except ValueError:
        pass
    bad = b"[broken"
    file.write_bytes(bad)
    run("global-on", True)
    assert file.read_bytes() == bad
    run("global-off", True)
    assert file.read_bytes() == bad
    print(
        "PASS status, on/off, duplicates, backups, BOM/CRLF, profiles, plugin settings, comments, concurrent edit, malformed TOML, isolated config"
    )
