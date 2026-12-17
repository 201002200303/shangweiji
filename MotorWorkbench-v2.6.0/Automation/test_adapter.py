"""End-to-end offline host and stdio smoke test, without real device access."""
import json
import socket
import tempfile
import os
import subprocess
import sys
import time
import urllib.error
from pathlib import Path
from unittest.mock import Mock, patch
import mwb


def sdk_fixture():
    b = mwb.Bench(12345)
    tx = dict(dut={"model": "catalog-gearbox"}, mode="series_gearbox", totalRatio=90,
              effectiveKt=7.5, origin="measured", effectiveRatedTorqueNm=120)
    fixture = dict(jointModule={"model": "A7216"}, transmission=tx,
                   context=dict(gearboxName="old-label", brakeName="B1"))
    responses = {
        "bench": {"bench": fixture},
        "state": dict(connected=True, port="COM7", firmware="2.4.4", latest={"fault": "None"}),
        "capabilities": dict(authorized=False, settings=dict(motorLimitMa=12500, feedforward=[{}, {}])),
    }
    b.api = Mock(side_effect=lambda path, **kwargs: responses[path])
    expected = dict(module="A7216", gearbox="catalog-gearbox", mode="series_gearbox", total_ratio=90,
                    effective_kt=7.5, kt_origin="measured", rated_nm=120, brake_name="B1", brake_points=2,
                    current_limit_a=12.5, connected=True, port="COM7", firmware="2.4.4", fault="None",
                    agent_session=False)
    info = b.info()
    assert {key: info[key] for key in expected} == expected
    responses["bench"] = fixture
    tx["dut"] = None
    assert b.info()["gearbox"] == "old-label"
    print("PASS all 15 info fields, catalog and manual gearbox names")


def sdk_data(root):
    b = mwb.Bench(12345)
    path = Path(root) / "measurement.csv"
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        stream.write("time_s,step,angle_deg,phase_a,dyn200_torque_nm,fault,run_id,zero_speed_release\n")
        for i in range(6596):
            stream.write(f"{i / 200},1,{i},-1.5,,None,00123,0\n")
    assert b.csv_path(root) == path
    rows = b.data(run_dir=root)
    assert [r["angle"] for r in rows] == list(range(6596))
    assert rows[1]["t"] == .005 and rows[1]["phaseA"] == -1.5 and rows[1]["torque"] is None
    assert rows[1]["stepIndex"] == 0 and rows[1]["sentZeroCurrent"] is False
    assert rows[1]["fault"] == "None" and rows[1]["run_id"] == "00123"
    assert b.data(path=path) == rows
    b.status = Mock(return_value={"archivePath": root, "historyCount": len(rows)})
    assert b.samples() == rows
    # Successful SDK runs pin their archive even after the host moves on to another trial.
    runner = mwb.Bench(12345)
    board = dict(connectionId=1, bootId=2, connected=True)
    runner._board = Mock(return_value=(board, {}, "fixture"))
    runner.api = Mock(return_value={"runId": "00123"})
    runner.status = Mock(return_value=dict(runId="00123", running=False, stopResult="Confirmed",
                                           historyCount=len(rows), archivePath=root))
    result = runner.openloop("current", 1, 1, 33)
    runner.status.side_effect = AssertionError("unexpected lookup of a different run")
    assert result["samples"] == len(rows) and runner.data() == rows and runner.csv_path() == path
    b.status.return_value = {"archivePath": root + "/unavailable", "historyCount": 6358}
    b.api = Mock(return_value={"full": True, "samples": rows[:6358]})
    assert b.data() == rows[:6358]
    b.api.assert_called_once_with("samples?full=1")
    print("PASS typed CSV 6596/6596, sample aliases and HTTP fallback 6358/6358")


def sdk_interrupts():
    b = mwb.Bench(12345)
    st = dict(connected=True, connectionId=1, bootId=2, running=False, calibrating=False)
    calls = []
    def request(port, path, body=None, timeout=60, headers=None):
        calls.append(path)
        if path == "capabilities":
            return dict(authorized=True, agentSessionToken="test-grant")
        assert headers == {"X-MWB-Agent-Session": "test-grant"}
        if path == "state":
            return dict(st)
        if path == "params":
            return {"params": dict(dynDecimals=3, dynSign=1)}
        if path == "axis":
            return {"fixtureKey": "fixture"}
        if path == "run/start":
            st["running"] = True
            return {"runId": "ours"}
        if path in ("calibrate/start", "calibrate/verify"):
            st["calibrating"] = True
            if path == "calibrate/verify":
                while st["calibrating"]:
                    time.sleep(.01)
            return {}
        if path == "automation/stop":
            assert body == {"runId": "ours"}
            st["running"] = False
            return {"stopConfirmed": True}
        if path == "calibrate/stop":
            st["calibrating"] = False
            return {"stopConfirmed": True}
        if path == "estop":
            st["running"] = False
            return {"stopConfirmed": True}
        raise AssertionError(path)

    def interrupt(state):
        assert state["running"] or state["calibrating"]
        calls.append("interrupt")
        raise KeyboardInterrupt("test")

    with patch.object(mwb, "call", request):
        for method, args in [(b.run, ([{}],)), (b.run_steps, ([{}],)), (b.stall, (1, 2, 3)),
                             (b.openloop, ("current", 1, 1, 3)), (b.calibrate, (1,)), (b.verify, (1,))]:
            try:
                method(*args, on_tick=interrupt)
            except KeyboardInterrupt as exc:
                assert str(exc) == "test"
            else:
                raise AssertionError("interrupt swallowed")
            assert calls[-2:] == ["interrupt", "calibrate/stop" if method in (b.verify, b.calibrate) else "automation/stop"]
            assert not st["running"] and not st["calibrating"]
        for failure in (Mock(side_effect=OSError("stop failed")), Mock(return_value={"stopConfirmed": False})):
            with patch.object(b, "stop", failure):
                try:
                    b.run([{}], on_tick=interrupt)
                except KeyboardInterrupt:
                    pass
                else:
                    raise AssertionError("interrupt swallowed")
                failure.assert_called_once_with()
                assert calls[-1] == "estop" and not st["running"]
    print("PASS session header, Ctrl+C on all six runners, scoped stop and emergency fallback")


def sdk_rejected_start():
    b = mwb.Bench(12345)
    b._board = Mock(return_value=({"connectionId": 1, "bootId": 2}, {}, "fixture"))
    b.stop, b.estop = Mock(), Mock()
    def reject(*args, **kwargs):
        raise ValueError("rejected") from urllib.error.HTTPError("", 400, "busy", {}, None)
    b.api = reject
    try:
        b.run([{}])
    except ValueError as exc:
        assert str(exc) == "rejected"
    else:
        raise AssertionError("rejection swallowed")
    b.stop.assert_not_called()
    b.estop.assert_not_called()
    print("PASS rejected start leaves unrelated activity untouched")


def virtual_interrupt(port, plan, caps):
    # Headless only accepts reviewed package starts. Keep real polling and scoped stop.
    b = mwb.Bench(port)
    info = b.info()
    assert info["agent_session"] and info["current_limit_a"] == caps["settings"]["motorLimitMa"] / 1000
    api = b.api
    def route(path, body=None, **kwargs):
        if path == "run/start":
            return api("automation/start", plan)
        return api(path, body, **kwargs)

    def fail(state):
        assert state["running"]
        if state["historyCount"] > 0:
            raise RuntimeError("monitor failed")

    with patch.object(b, "_board", return_value=(caps, {}, caps["fixture"]["fixtureKey"])), \
            patch.object(b, "api", route), patch.object(b, "stop", wraps=b.stop) as stop:
        try:
            b.run([{"durationS": 9}], on_tick=fail)
        except RuntimeError as exc:
            assert str(exc) == "monitor failed"
        else:
            raise AssertionError("callback error swallowed")
        stop.assert_called_once_with()
    end = b.status()
    assert end["running"] is False and end["stopConfirmed"] and end["authorized"]
    print("PASS on_tick exception immediately stopped the virtual host run")


def virtual_full_data(port, plan):
    b = mwb.Bench(port)
    plan = dict(plan, values=dict(plan["values"], hold=11))
    b.api("automation/start", plan)
    end = mwb.wait_idle(port, 55)
    assert end["stopConfirmed"] and end["historyCount"] > 6000, end
    full = b.api("samples?full=1")
    assert full["full"] and full["runId"] == end["runId"]
    raw = full["samples"]
    assert len(b.api("samples")["samples"]) < len(raw) == end["historyCount"]
    csv_rows = b.data()
    assert [row["t"] for row in csv_rows] == [row["t"] for row in raw]
    assert b.csv_path().parent == Path(end["archivePath"])
    print(f"PASS virtual full HTTP and CSV {len(raw)}/{end['historyCount']}, chart still decimated")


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
            info = mwb.Bench(port).info()
            assert info["module"] == "SDK-fixture" and info["effective_kt"] == 1.25, info
            assert info["rated_nm"] == 15 and info["total_ratio"] == 9 and info["brake_name"] == "test-brake"
            assert info["mode"] == "direct" and info["gearbox"] is None and not info["agent_session"]
            print("PASS nested /api/bench module, transmission, Kt and brake")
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
            virtual_interrupt(port, plan, caps)
            if "agentSessionToken" in caps:  # New source build, also retain packaged v3.0.0 coverage.
                assert caps["agentSessionToken"]
                try:
                    mwb.call(port, "automation/start", plan, headers={"X-MWB-Agent-Session": "stale"})
                except ValueError as exc:
                    assert "托管" in str(exc)
                else:
                    raise AssertionError("stale grant accepted")
                virtual_full_data(port, plan)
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
        os.environ["MWB_DATA_ROOT"]=root
        sdk_fixture()
        sdk_data(root)
        sdk_interrupts()
        sdk_rejected_start()
        context = Path(root) / "bench_context.json"
        context.write_text(json.dumps(dict(moduleName="SDK-fixture", customKtNmPerA=1.25,
                                           customRated=15, customRatio=9, brakeName="test-brake")), encoding="utf-8")
        test(exe)
        context.unlink()
        optional_limits(exe)
        envelope(exe)
