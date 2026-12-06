"""End-to-end offline host and stdio smoke test, without real device access."""
import json
import socket
import subprocess
import sys
import time
from pathlib import Path
import mwb


def test(exe):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    with subprocess.Popen([str(exe), "--headless", f"--port={port}"], stdin=subprocess.PIPE) as host:
        try:
            for _ in range(80):
                try:
                    state = mwb.invoke(port, "status", {})
                    break
                except OSError:
                    time.sleep(.1)
            else:
                raise RuntimeError("offline host unavailable")
            assert not state["connected"]
            for path in ("connect", "params", "experiments/grant", "automation/start"):
                try:
                    mwb.call(port, path, {})
                    raise AssertionError(path)
                except ValueError as exc:
                    assert "无窗口" in str(exc)
            catalog = mwb.invoke(port, "packages", {})["packages"]
            d = next(x for x in catalog if x["id"] == "load-sweep")
            plan = dict(id=d["id"], digest=d["digest"], simulate=True,
                        values={p[0]: p[3] for p in d["parameters"]})
            assert mwb.invoke(port, "review", {"plan": plan})["review"]["allowed"]
            run = mwb.invoke(port, "simulate", {"plan": plan})
            try:
                mwb.invoke(port, "stop", {"runId": "stale"})
                raise AssertionError("stale stop accepted")
            except ValueError:
                pass
            time.sleep(.25)
            assert mwb.invoke(port, "stop", {"runId": run["runId"]})["stopConfirmed"]
            msgs = [{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}},
                    {"jsonrpc":"2.0","method":"notifications/initialized"},
                    {"jsonrpc":"2.0","id":2,"method":"tools/list"},
                    {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"status","arguments":{}}}]
            proc = subprocess.run([sys.executable, mwb.__file__, "--port", str(port), "mcp"],
                                  input="".join(json.dumps(m)+"\n" for m in msgs), text=True,
                                  capture_output=True, check=True, timeout=20)
            replies = [json.loads(line)["result"] for line in proc.stdout.splitlines()]
            assert replies[0]["protocolVersion"] == "2025-06-18"
            assert len(replies[1]["tools"]) == len(mwb.TOOLS)
            assert not replies[2]["isError"]
            print("PASS offline host, restricted endpoints, scoped stop, MCP lifecycle/list/call")
        finally:
            host.stdin.close()
            host.wait(timeout=15)


if __name__ == "__main__":
    test(Path(sys.argv[1]).resolve())
