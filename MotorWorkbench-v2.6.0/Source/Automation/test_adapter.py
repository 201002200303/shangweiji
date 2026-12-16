"""End-to-end offline host and stdio smoke test, without real device access."""
import json
import socket
import tempfile
import os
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
            assert len(mwb.invoke(port,"modules",{})["modules"])>=8
            assert "suggested" in mwb.invoke(port,"bench",{})["bench"]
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
            for i,name in enumerate(("modules","bench"),4):
                msgs.append(dict(jsonrpc="2.0",id=i,method="tools/call",params=dict(name=name,arguments={})))
                answer=json.loads(subprocess.check_output([sys.executable,mwb.__file__,"--port",str(port),name],text=True))
                assert name in answer
            proc = subprocess.run([sys.executable, mwb.__file__, "--port", str(port), "mcp"],
                                  input="".join(json.dumps(m)+"\n" for m in msgs), text=True,
                                  capture_output=True, check=True, timeout=20)
            replies = [json.loads(line)["result"] for line in proc.stdout.splitlines()]
            assert replies[0]["protocolVersion"] == "2025-06-18"
            assert len(replies[1]["tools"]) == len(mwb.TOOLS)
            assert all(not r["isError"] for r in replies[2:])
            print("PASS offline host, restricted endpoints, scoped stop, MCP lifecycle/list/call")
        finally:
            host.stdin.close()
            host.wait(timeout=15)


def optional_limits(exe):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    with subprocess.Popen([str(exe), "--headless", f"--port={port}", "--allow-physical"],
                          stdin=subprocess.PIPE) as host:
        try:
            for _ in range(100):
                try:
                    mwb.invoke(port, "status", {})
                    break
                except OSError:
                    time.sleep(.1)
            state = mwb.invoke(port, "connect", {"device":"virtual"})
            assert state["authorized"] and all(state["envelope"][k] is None for k in
                ("maxTorqueNm", "maxCurrentA", "maxVoltageV", "expiresUtc"))
            caps = mwb.invoke(port, "capabilities", {})
            assert caps["fixture"]["fixtureKey"] == mwb.invoke(port, "bench", {})["bench"]["fixtureKey"]
            assert caps["settingsStatus"] == "readback" and caps["bootId"] == state["bootId"]
            d = next(p for p in mwb.invoke(port, "packages", {})["packages"] if p["id"] == "load-sweep")
            plan = dict(id=d["id"], digest=d["digest"], simulate=False, values={p[0]:p[3] for p in d["parameters"]})
            assert mwb.invoke(port, "review", {"plan":plan})["review"]["allowed"]
            plan.update(connectionId=caps["connectionId"],bootId=caps["bootId"])
            run = mwb.invoke(port, "start", {"plan":plan})
            time.sleep(.25)
            assert mwb.invoke(port, "stop", {"runId":run["runId"]})["stopConfirmed"]
            print("PASS physical grant with no numeric caps on virtual board, capabilities, review, run and stop")
        finally:
            host.stdin.close()
            host.wait(timeout=15)


def envelope(exe):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    with subprocess.Popen([str(exe), "--headless", f"--port={port}", "--allow-physical",
                           "--max-torque=2", "--max-current=9"], stdin=subprocess.PIPE) as host:
        try:
            for _ in range(100):
                try:
                    state = mwb.invoke(port, "status", {})
                    break
                except OSError:
                    time.sleep(.1)
            assert not state["connected"]
            state = mwb.invoke(port, "connect", {"device":"virtual"})
            assert state["envelope"]["maxVoltageV"] is None
            caps = mwb.invoke(port, "capabilities", {})
            assert caps["authorized"] and "Speed" in caps["modes"] and caps["settings"]["motorLimitMa"] > 0
            d = next(x for x in mwb.invoke(port,"packages",{})["packages"] if x["id"]=="backlash")
            values = {p[0]:p[3] for p in d["parameters"]}
            values.update(period=2, checkPeriod=2, count=1)
            plan = dict(id=d["id"], digest=d["digest"], values=values, simulate=False)
            def reject(word):
                try:
                    mwb.invoke(port,"start",{"plan":plan})
                except ValueError as exc:
                    assert word in str(exc), exc
                else:
                    raise AssertionError(word)
            reject("connectionId")
            plan.update(connectionId=caps["connectionId"]+1,bootId=caps["bootId"])
            reject("connectionId")
            plan.update(connectionId=caps["connectionId"],bootId=caps["bootId"]+1)
            reject("connectionId")
            plan["bootId"]=caps["bootId"]
            for key, high, word in [("rated",100,"扭矩"),("current",10,"电流"),("volts",11,"电压")]:
                old,values[key] = values[key],high
                reject(word)
                values[key] = old
            for check in (True,False,False):
                values["kp"] += .01
                plan["checkOnly"] = check
                run = mwb.invoke(port,"start",{"plan":plan})
                for _ in range(200):
                    state = mwb.invoke(port,"status",{})
                    if not state["running"]:
                        break
                    time.sleep(.1)
                assert state["runId"]==run["runId"] and state["stopResult"]=="Confirmed" and state["hasReport"],state
            stopped=mwb.call(port,"estop",{})
            assert stopped["stopConfirmed"] and "急停已锁存" in stopped["motionBlock"] and not stopped["authorized"]
            reject("托管")
            print("PASS explicit headless envelope, virtual connect, bounds, precheck, repeated changed plans, estop revoke")
        finally:
            host.stdin.close()
            host.wait(timeout=15)


if __name__ == "__main__":
    exe = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parents[1]/"MotorWorkbench.exe"
    with tempfile.TemporaryDirectory() as root:
        os.environ["MWB_TEST_DATA"]=root
        test(exe)
        optional_limits(exe)
        envelope(exe)
