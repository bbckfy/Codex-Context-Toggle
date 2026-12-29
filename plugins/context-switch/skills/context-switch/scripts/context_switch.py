"""Request a chat-local context change, or explicitly edit user defaults."""

import argparse
import codecs
import json
import os
import re
import sys
import tempfile
import time
import uuid
from datetime import datetime
from pathlib import Path

import tomllib

WINDOW = "model_context_window"
COMPACT = "model_auto_compact_token_limit"
LONG = {WINDOW: 1_000_000, COMPACT: 900_000}
ENTRY = re.compile(
    rf"""^([ \t]*(["']?)({WINDOW}|{COMPACT})\2[ \t]*=[ \t]*)([^\s#]+)([ \t]*(?:#.*)?)$"""
)


def edit(raw, action):
    text = raw.decode("utf-8-sig")
    config = tomllib.loads(text)
    target = config.copy()
    if action == "on":
        target.update(LONG)
    elif action == "off":
        for key in LONG:
            target.pop(key, None)
    else:
        return raw
    if target == config:
        return raw
    newline = "\r\n" if "\r\n" in text else "\n"
    lines = text.splitlines(keepends=True)
    pending = dict(LONG) if action == "on" else {}
    for index, line in enumerate(lines):
        if line.lstrip().startswith("["):
            break
        body = line.rstrip("\r\n")
        match = ENTRY.fullmatch(body)
        if not match or match[3] not in config:
            continue
        key, ending = match[3], line[len(body) :]
        if action == "on":
            pending.pop(key, None)
            lines[index] = f"{match[1]}{LONG[key]}{match[5]}{ending}"
        else:
            lines[index] = match[5].lstrip() + ending if "#" in match[5] else ""
    result = "".join(f"{k} = {v}{newline}" for k, v in pending.items()) + "".join(lines)
    # Reject ambiguous layouts, including assignment-like text in multiline strings.
    if tomllib.loads(result) != target:
        raise ValueError("无法安全定位顶层设置，已取消写入。")
    return (
        codecs.BOM_UTF8 if raw.startswith(codecs.BOM_UTF8) else b""
    ) + result.encode()


def commit(path, original, updated):
    if path.is_symlink() or not path.is_file():
        raise ValueError("只支持已有的普通 config.toml 文件。")
    folder = path.parent / "context-switch-backups"
    folder.mkdir(mode=0o700, exist_ok=True)
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    backup = folder / f"config-{stamp}.toml.bak"
    with backup.open("xb") as out:
        out.write(original)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        temporary = Path(out.name)
        try:
            out.write(updated)
            out.flush()
            os.fsync(out.fileno())
        except BaseException:
            out.close()
            temporary.unlink(missing_ok=True)
            raise
    try:
        if path.read_bytes() != original:
            raise ValueError("配置在操作期间发生变化，已取消写入，请重试。")
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)
    return backup


def model_info(home, name):
    try:
        models = json.loads((home / "models_cache.json").read_bytes())["models"]
        model = next(item for item in models if item["slug"] == name)
        return {k: model.get(k) for k in ("context_window", "max_context_window")}
    except (OSError, StopIteration, KeyError, TypeError, ValueError):
        return None


def live(home, action):
    tid = os.environ.get("CODEX_THREAD_ID", "")
    if not re.fullmatch(r"[0-9a-fA-F-]{36}", tid):
        return {"phase": "no_thread"}
    path = home / "context-toggle" / "live" / (tid + ".json")
    legacy = home / "context-switch"
    if not path.exists() and (legacy / "bin" / "ContextSwitch.exe").is_file():
        path = legacy / "live" / (tid + ".json")
    req = path.with_suffix(".request")
    try:
        status = json.loads(path.read_bytes())
        if not isinstance(status, dict) or not re.fullmatch(
            "[0-9a-f]{32}", status.get("instance", "")
        ):
            return {"phase": "invalid_state"}
    except (OSError, ValueError):
        return {"phase": "not_connected"}
    now = int(time.time())
    if status.get("phase") == "detached" or now - status.get("at", 0) > 3600:
        return {"phase": "stale"}
    if not status.get("idleSwitch") or not status.get("adapterVersion"):
        return {"phase": "restart_required", "observed": status.get("observed")}
    if action in ("on", "off"):
        if status.get("phase") == "applying":
            return {"phase": "applying", "expected": status.get("expected")}
        model = status["model"]
        limits = model_info(home, model)
        if (
            not limits
            or not limits.get("context_window")
            or not limits.get("max_context_window")
        ):
            return {"phase": "missing_catalog"}
        if not status.get("used") or (
            not status.get("observed") and not status.get("idleSwitch")
        ):
            return {"phase": "missing_measurement"}
        window = (
            limits["context_window"]
            if action == "off"
            else min(1000000, limits["max_context_window"])
        )
        projected = status.get("normal" if action == "off" else "extended") or window
        if status["used"] + 16000 >= min(projected, window * 9 // 10):
            return {
                "phase": "insufficient_space",
                "used": status["used"],
                "target": window,
            }
        message = dict(
            action=action,
            request=str(uuid.uuid4()),
            instance=status["instance"],
            model=model,
            at=now,
        )
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
            temp = Path(f.name)
            f.write(json.dumps(message).encode())
        try:
            os.replace(temp, req)
        finally:
            temp.unlink(missing_ok=True)
    try:
        pending = json.loads(req.read_bytes())
        if (
            pending["instance"] == status["instance"]
            and pending["request"] != status["request"]
            and pending["model"] == status["model"]
            and pending["action"] in ("on", "off")
            and status["phase"] != "applying"
        ):
            age = now - pending["at"]
            if not -60 <= age <= 3600:
                status["phase"] = "expired"
            elif status.get("running") or status.get("queueBusy"):
                status["phase"] = "queued"
            else:
                status["phase"] = "applying" if age < 8 else "delayed"
            status["action"] = pending["action"]
            status.pop("expected", None)
    except (OSError, ValueError, KeyError, TypeError):
        pass
    return {
        key: status[key]
        for key in ("phase", "action", "model", "observed", "expected", "used")
        if key in status
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "action",
        choices=["status", "on", "off", "global-on", "global-off"],
        nargs="?",
        default="status",
    )
    action = parser.parse_args().action
    home = Path(os.environ.get("CODEX_HOME") or Path.home() / ".codex").expanduser()
    path = home / "config.toml"
    if not action.startswith("global-") and not path.exists():
        print(json.dumps({"chat": live(home, action), "global_changed": False}))
        return
    original = path.read_bytes()
    updated = (
        edit(original, action.removeprefix("global-"))
        if action.startswith("global-")
        else original
    )
    backup = commit(path, original, updated) if updated != original else None
    config = tomllib.loads(path.read_bytes().decode("utf-8-sig"))
    values = {key: config[key] for key in LONG if key in config}
    mode = "1M" if values == LONG else ("custom" if values else "default")
    chat = live(home, action)
    print(
        json.dumps(
            {
                "chat": chat,
                "global_mode": mode,
                "global_changed": bool(backup),
                "backup": str(backup) if backup else None,
                "global_overrides": values,
                "configured_model": config.get("model"),
                "cached_model_limits": model_info(home, config.get("model")),
                "current_thread_window": chat.get("observed") or None,
            },
            ensure_ascii=False,
            indent=2,
        )
    )


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        main()
    except (tomllib.TOMLDecodeError, UnicodeError):
        sys.exit("无法安全解析 UTF-8 TOML 配置，请检查文件格式。")
    except (OSError, ValueError) as exc:
        sys.exit(str(exc))
