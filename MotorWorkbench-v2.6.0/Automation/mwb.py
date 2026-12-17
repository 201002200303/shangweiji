"""MotorWorkbench local CLI and MCP stdio adapter. Python 3.9+, standard library."""
import argparse
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import time
import urllib.request
import urllib.error


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def call(port, path, body=None, timeout=60):
    if not 1 <= port <= 65535:
        raise ValueError("Specify a valid port (1..65535) or omit --port for auto-discovery")
    data = None if body is None else json.dumps(body, ensure_ascii=False).encode()
    request = urllib.request.Request(f"http://127.0.0.1:{port}/api/{path}", data,
                                     {"Content-Type": "application/json"})
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    try:
        with opener.open(request, timeout=timeout) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        raw = exc.read().decode("utf-8", errors="replace")
        try:
            msg = json.loads(raw).get("error", raw)
        except Exception:
            msg = raw or str(exc)
        raise ValueError(msg) from exc


def discover_port():
    """Auto-discover the running MotorWorkbench local HTTP port on Windows."""
    try:
        out = subprocess.check_output(
            ["netsh", "http", "show", "servicestate", "view=requestq"],
            stderr=subprocess.DEVNULL, text=True, timeout=5
        )
    except Exception as exc:
        raise ValueError(f"无法自动发现端口，请传 --port <端口>：{exc}") from exc
    candidates = []
    for m in re.finditer(r"127\.0\.0\.1:(\d+)", out):
        p = int(m.group(1))
        if p not in candidates:
            candidates.append(p)
    for p in candidates:
        try:
            st = call(p, "state", timeout=1.0)
            if isinstance(st, dict) and "version" in st and "connected" in st:
                return p
        except Exception:
            continue
    raise ValueError("未发现运行中的 MotorWorkbench 桌面实例，请先启动 MotorWorkbench.exe 或手动指定 --port")


def wait_idle(port, timeout_s=120):
    t0 = time.monotonic()
    while time.monotonic() - t0 < timeout_s:
        s = call(port, "state", timeout=10)
        if not s.get("running") and not s.get("calibrating") and not s.get("debugging"):
            return s
        time.sleep(0.25)
    raise TimeoutError(f"等待台架空闲超时 ({timeout_s}s)")


def ensure_board(port):
    st = call(port, "state")
    if not st.get("connected"):
        raise ValueError(f"台架未连接串口（可用串口：{st.get('ports', [])}），请先执行：python Automation/mwb.py connect <COM口>")
    prm = call(port, "params")["params"]
    ax = call(port, "axis", {})
    return st, prm, ax.get("fixtureKey") or ""


def summarize_history(port):
    hist = call(port, "history").get("samples", [])
    if not hist:
        return {"samples": 0}
    trq = [x["torque"] for x in hist if x.get("torque") is not None]
    spd = [x["speed"] for x in hist if x.get("speed") is not None]
    amp = [x["phaseA"] for x in hist if x.get("phaseA") is not None]
    outv = [x["outMeasV"] for x in hist if x.get("outMeasV") is not None]
    res = {
        "samples": len(hist),
        "torqueNm": [round(min(trq), 3), round(max(trq), 3)] if trq else None,
        "speedRpm": [round(min(spd), 2), round(max(spd), 2)] if spd else None,
        "phaseA": [round(min(amp), 2), round(max(amp), 2)] if amp else None,
        "brakeV": [round(min(outv), 3), round(max(outv), 3)] if outv else None,
    }
    pairs = [(x["targetTorque"], x["torque"]) for x in hist
             if x.get("targetTorque") is not None and x.get("torque") is not None]
    if pairs and max(abs(a) for a, _ in pairs) > 0.2:
        errs = [b - a for a, b in pairs]
        res["torqueRmsErrNm"] = round(math.sqrt(sum(e * e for e in errs) / len(errs)), 3)
        res["torqueMaxErrNm"] = round(max(abs(e) for e in errs), 3)
    return res


def invoke(port, name, args):
    if name in ("modules", "bench", "capabilities"):
        return call(port, name)
    if name == "status":
        state = call(port, "state")
        return {k: state.get(k) for k in (
            "version", "connected", "port", "connectionId", "bootId", "firmware", "running",
            "runId", "status", "runElapsedS", "runTotalS", "lastError", "motionBlock",
            "stopResult", "stopMessage", "archivePath", "analysisStatus", "hasReport", "envelope",
            "authorized", "activity", "modeMask", "periodMs", "supportsStall", "channels", "latest",
            "transport", "calibrating", "debugging", "stopConfirmed", "lockStage", "lockedBrakeV")}
    if name == "info":
        st = call(port, "state")
        bench = call(port, "bench")
        prm = call(port, "params")["params"] if st.get("connected") else None
        return {
            "port": port,
            "connected": st.get("connected"),
            "device": st.get("port") or st.get("ports"),
            "firmware": st.get("firmware"),
            "periodMs": st.get("periodMs"),
            "activePreset": st.get("activePreset"),
            "module": (bench.get("jointModule") or {}).get("model"),
            "effectiveKt": (bench.get("transmission") or {}).get("effectiveKt"),
            "boardCurrentLimitA": prm["motorLimitMa"] / 1000.0 if prm else None,
            "brakeCurvePoints": len(prm.get("feedforward", [])) if prm else 0,
            "fault": (st.get("latest") or {}).get("fault"),
            "torqueNm": (st.get("latest") or {}).get("torque"),
            "motorC": (st.get("latest") or {}).get("motorC"),
            "mosC": (st.get("latest") or {}).get("mosC"),
        }
    if name == "packages":
        return call(port, "experiments")
    if name in ("review", "simulate"):
        plan = dict(args["plan"])
        if name == "review":
            plan["automation"] = True
        if name == "simulate":
            plan["simulate"] = True
        return call(port, "experiments/review" if name == "review" else "automation/simulate", plan)
    if name == "connect":
        dev = args["device"]
        if dev == "virtual":
            return call(port, "automation/connect", {"port": "virtual"})
        return call(port, "connect", {"transport": "h723-serial", "port": dev})
    if name == "start":
        return call(port, "automation/start", args["plan"])
    if name == "stop":
        return call(port, "automation/stop", {"runId": args["runId"]}) if args.get("runId") else call(port, "run/stop", {})
    if name == "estop":
        return call(port, "estop", {})
    if name == "clear":
        return call(port, "clear-fault", {})
    if name == "zero":
        ensure_board(port)
        z = call(port, "zero-torque", {})
        return {"ok": True, "dynZeroMilliNm": z.get("dynZeroMilliNm"), "torqueNm": (z.get("state") or {}).get("latest", {}).get("torque")}
    if name == "verify":
        st, prm, _ = ensure_board(port)
        req = {
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "dynDecimals": prm["dynDecimals"], "dynSign": prm["dynSign"],
            "targetNm": args["target"], "currentA": args.get("current", 10.0),
            "speedRpm": args.get("speed", 20.0), "threeLoads": False,
            "timeoutS": args.get("timeout", 15.0),
        }
        if args.get("tol") is not None:
            req["toleranceNm"] = args["tol"]
        v = call(port, "calibrate/verify", req, timeout=90).get("verify", {})
        return {k: v.get(k) for k in ("passed", "status", "targetNm", "avgMeasuredNm", "avgErrorNm", "maxErrorNm", "samples")}
    if name == "calibrate":
        st, prm, _ = ensure_board(port)
        call(port, "calibrate/start", {
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "dynDecimals": prm["dynDecimals"], "dynSign": prm["dynSign"],
            "maxTorqueNm": args["max_nm"], "currentA": args.get("current", 10.0),
            "speedRpm": args.get("speed", 20.0), "maxMv": int(round(args.get("max_v", 6.0) * 1000)),
            "stepMv": int(round(args.get("step_v", 0.5) * 1000)),
            "bidirectional": not args.get("one_way", False), "stopCurrentRatio": 0,
        })
        end = wait_idle(port, timeout_s=180)
        curve = end.get("scanCurve") or []
        applied = False
        if curve and not args.get("no_apply", False):
            prm2 = call(port, "params")["params"]
            call(port, "params", {
                "feedforward": curve, "connectionId": st["connectionId"], "bootId": st["bootId"],
                "expectedDigest": prm2["digest"], "persist": False,
            })
            applied = True
        return {
            "points": len(curve),
            "maxNm": round(max((p["torqueMnm"] / 1000.0 for p in curve), default=0.0), 3),
            "ktNmPerA": (end.get("calFit") or {}).get("ktNmPerA"),
            "appliedToRam": applied,
            "stopReason": end.get("calStopReason"),
            "lastError": end.get("lastError"),
        }
    if name == "identify":
        st, _, fkey = ensure_board(port)
        kind = args["kind"]
        call(port, "calibrate/verify", {
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "identify": kind, "fixtureKey": fkey,
            "maxA": args.get("max_a", 6.0), "volts": args.get("lock_v", 2.5),
            "slew": args.get("slew", 6.0), "slip": 0, "trip": 0,
        }, timeout=120)
        ax = call(port, "axis", {})
        cand = ax.get("records", {}).get("dynamicResult" if kind == "dynamic" else "motor", {}).get("candidate")
        if cand and (cand.get("kt") or cand.get("stiffness")) and not args.get("no_adopt", False):
            call(port, "axis", {
                "fixtureKey": ax.get("fixtureKey", fkey), "kind": kind,
                "select": True, "at": cand["at"], "simulation": False,
            })
        return cand or {"error": "未生成有效辨识结果"}
    if name == "openloop":
        st, _, fkey = ensure_board(port)
        brake_v = args.get("brake_v", 0.0)
        brake_nm = args.get("brake_nm", 0.0)
        brake_mode = "lock_nm" if brake_nm > 0 else ("direct_v" if brake_v > 0 else "off")
        step = {
            "id": "s1", "name": f"openloop-{args['motor_mode']}", "enabled": True,
            "mode": "dual", "durationS": args["duration"],
            "motorMode": args["motor_mode"], "motorShape": args.get("shape", "sine"),
            "motorStart": args.get("center", 0.0), "motorEnd": args.get("center", 0.0),
            "motorAmp": args["amp"], "motorFreqHz": args["freq"], "motorDuty": 0.5,
            "motorCurrentA": args.get("current_limit", 10.0),
            "motorSpeedLimitRpm": args.get("speed_limit", 120.0),
            "brakeMode": brake_mode, "brakeShape": "const",
            "brakeStart": brake_nm if brake_nm > 0 else brake_v,
            "brakeEnd": brake_nm if brake_nm > 0 else brake_v,
            "brakeAmp": 0.0, "brakeFreqHz": 0.5, "brakeDuty": 0.5,
            "waitForOut1": brake_mode in ("direct_v", "lock_nm"),
            "lockSpeedRpm": 20.0, "lockCurrentA": args.get("current_limit", 10.0),
            "lockTimeoutS": 15.0, "lockMinRpm": 0,
        }
        call(port, "run/start", {
            "groups": [{"id": "g1", "name": "openloop", "enabled": True, "repeatPolicy": "once", "repeatCount": 1, "repeatDurationS": 60, "steps": [step]}],
            "globalRepeatPolicy": "once", "globalRepeatCount": 1, "globalRepeatDurationS": 60,
            "previewOnly": False, "connectionId": st["connectionId"], "bootId": st["bootId"], "fixtureKey": fkey or None,
        })
        end = wait_idle(port, timeout_s=max(45, args["duration"] + 30))
        return {"stopResult": end.get("stopResult"), "lastError": end.get("lastError"), "archivePath": end.get("archivePath"), **summarize_history(port)}
    if name == "stall":
        st, _, fkey = ensure_board(port)
        shape = args.get("shape", "sine")
        is_sine = shape == "sine"
        step = {
            "id": "s1", "name": f"stall-{shape}", "enabled": True,
            "mode": "sine_stall" if is_sine else "stall", "durationS": args["duration"],
            "stallServo": args.get("servo", "auto"), "sensitivity": args.get("sensitivity", "balanced"),
            "stallLockV": args.get("lock_v", 2.5), "stallMaxCurrentA": args.get("current_limit", 10.0),
            "stallShape": shape, "stallStartNm": 0.0, "stallEndNm": 0.0,
            "stallAmpNm": args["peak"], "stallFreqHz": 1.0 / args["period"], "stallDuty": 0.5,
            "sineStallPeakNm": args["peak"], "sineStallPeriodS": args["period"], "sineStallRampAps": 1.0,
        }
        call(port, "run/start", {
            "groups": [{"id": "g1", "name": "stall", "enabled": True, "repeatPolicy": "once", "repeatCount": 1, "repeatDurationS": 60, "steps": [step]}],
            "globalRepeatPolicy": "once", "globalRepeatCount": 1, "globalRepeatDurationS": 60,
            "previewOnly": False, "connectionId": st["connectionId"], "bootId": st["bootId"], "fixtureKey": fkey or None,
        })
        end = wait_idle(port, timeout_s=max(60, args["duration"] + 35))
        return {"stopResult": end.get("stopResult"), "lastError": end.get("lastError"), "archivePath": end.get("archivePath"), **summarize_history(port)}
    if name == "analyze":
        result = call(port, "experiments/analyze", {k: args[k] for k in ("csv", "peak", "period", "name")})
        return {k: result[k] for k in ("folder", "metrics")}
    raise ValueError("Unknown tool")


TOOLS = {
    "info": ("One-shot summary: connection, device, firmware, active fixture, effective Kt, board current limit and latest telemetry", {}),
    "capabilities": ("Read supported modes, board RAM limits, calibration, fixture and optional grant limits", {}),
    "modules": ("List joint modules and sources", {}),
    "bench": ("Read fixture, recommendations and encoder", {}),
    "status": ("Read run identity, progress, stop outcome and archive location", {}),
    "packages": ("List installed experiment definitions, parameter defaults and digests", {}),
    "review": ("Read-only preflight. Supply id, digest, values, checkOnly and simulate in plan", {"plan": "object"}),
    "simulate": ("Start an isolated virtual run only", {"plan": "object"}),
    "connect": ("Connect the specified board serial port or virtual", {"device": "string"}),
    "start": ("Run an authorized package. Include connectionId and bootId from the reviewed board in plan", {"plan": "object"}),
    "stop": ("Request stop of the specified running trial and return confirmation", {"runId": "string"}),
    "estop": ("Immediate hardware-latched emergency stop", {}),
    "clear": ("Clear latched emergency stop fault after confirming bench safety", {}),
    "zero": ("Zero the DYN-200 torque sensor at rest", {}),
    "verify": ("Run steady-state verification at targetNm on the connected board", {"target": "number"}),
    "calibrate": ("Run bidirectional brake calibration up to max_nm and apply to RAM", {"max_nm": "number"}),
    "analyze": ("Reanalyze supplied paired CSV text without motion. Writes a new local report",
                {"csv": "string", "peak": "number", "period": "number", "name": "string"}),
}


def rpc(port, request):
    mid = request.get("id")
    method = request.get("method")
    params = request.get("params", {})
    if "id" not in request:
        return None
    reply = {"jsonrpc": "2.0", "id": mid}
    if method == "initialize":
        supported = ("2025-06-18", "2025-03-26", "2024-11-05")
        version = params.get("protocolVersion")
        result = {"protocolVersion": version if version in supported else supported[0],
                  "capabilities": {"tools": {}}, "serverInfo": {"name": "motorworkbench", "version": "3.0.0"}}
    elif method == "ping":
        result = {}
    elif method == "tools/list":
        result = {"tools": [
            {"name": name, "description": desc, "inputSchema": {
                "type": "object", "properties": {k: {"type": v} for k, v in fields.items()},
                "required": list(fields), "additionalProperties": False}}
            for name, (desc, fields) in TOOLS.items()]}
    elif method == "tools/call":
        try:
            output = invoke(port, params["name"], params.get("arguments", {}))
            message = json.dumps(output, ensure_ascii=False)
            failed = False
        except Exception as exc:
            message, failed = str(exc), True
        result = {"content": [{"type": "text", "text": message}], "isError": failed}
    else:
        return dict(reply, error={"code": -32601, "message": "Unknown method"})
    return dict(reply, result=result)


def serve(port):
    for line in sys.stdin.buffer:
        try:
            reply = rpc(port, json.loads(line))
        except Exception as exc:
            reply = {"jsonrpc": "2.0", "id": None, "error": {"code": -32600, "message": str(exc)}}
        if reply is not None:
            print(json.dumps(reply), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=0, help="Local port (omit to auto-discover running MotorWorkbench)")
    sub = parser.add_subparsers(dest="cmd", required=True)
    for name in ("info", "packages", "status", "modules", "bench", "capabilities", "mcp", "zero", "estop", "clear"):
        sub.add_parser(name)
    sub.add_parser("connect").add_argument("device")
    for name in ("review", "simulate", "start"):
        sub.add_parser(name).add_argument("file", type=Path)
    p_stop = sub.add_parser("stop")
    p_stop.add_argument("runId", nargs="?", default="")
    sub.add_parser("host").add_argument("exe", type=Path)

    p_ver = sub.add_parser("verify")
    p_ver.add_argument("target", type=float)
    p_ver.add_argument("--current", type=float, default=10.0)
    p_ver.add_argument("--speed", type=float, default=20.0)
    p_ver.add_argument("--tol", type=float, default=None)
    p_ver.add_argument("--timeout", type=float, default=15.0)

    p_cal = sub.add_parser("calibrate")
    p_cal.add_argument("max_nm", type=float)
    p_cal.add_argument("--current", type=float, default=10.0)
    p_cal.add_argument("--speed", type=float, default=20.0)
    p_cal.add_argument("--max-v", type=float, default=6.0)
    p_cal.add_argument("--step-v", type=float, default=0.5)
    p_cal.add_argument("--one-way", action="store_true")
    p_cal.add_argument("--no-apply", action="store_true")

    p_id = sub.add_parser("identify")
    p_id.add_argument("kind", choices=("motor", "dynamic"))
    p_id.add_argument("--max-a", type=float, default=6.0)
    p_id.add_argument("--lock-v", type=float, default=2.5)
    p_id.add_argument("--slew", type=float, default=6.0)
    p_id.add_argument("--no-adopt", action="store_true")

    p_ol = sub.add_parser("openloop")
    p_ol.add_argument("motor_mode", choices=("current", "position", "speed"))
    p_ol.add_argument("amp", type=float)
    p_ol.add_argument("freq", type=float)
    p_ol.add_argument("duration", type=float)
    p_ol.add_argument("--center", type=float, default=0.0)
    p_ol.add_argument("--shape", default="sine")
    p_ol.add_argument("--current-limit", type=float, default=10.0)
    p_ol.add_argument("--speed-limit", type=float, default=120.0)
    p_ol.add_argument("--brake-v", type=float, default=0.0)
    p_ol.add_argument("--brake-nm", type=float, default=0.0)

    p_st = sub.add_parser("stall")
    p_st.add_argument("peak", type=float)
    p_st.add_argument("period", type=float)
    p_st.add_argument("duration", type=float)
    p_st.add_argument("--shape", choices=("sine", "triangle"), default="sine")
    p_st.add_argument("--lock-v", type=float, default=2.5)
    p_st.add_argument("--current-limit", type=float, default=10.0)
    p_st.add_argument("--servo", choices=("auto", "current", "position"), default="auto")
    p_st.add_argument("--sensitivity", choices=("smooth", "balanced", "fast"), default="balanced")

    analyze = sub.add_parser("analyze")
    analyze.add_argument("file", type=Path)
    analyze.add_argument("--peak", required=True, type=float)
    analyze.add_argument("--period", required=True, type=float)

    args = parser.parse_args()
    port = args.port if args.port else (0 if args.cmd == "host" else discover_port())
    if args.cmd == "host":
        if not 1 <= port <= 65535:
            parser.error("host requires --port 1..65535")
        with subprocess.Popen([str(args.exe.resolve()), "--headless", f"--port={port}"],
                              stdin=subprocess.PIPE) as proc:
            try:
                input("Offline host. Press Enter after stopping trials to close.\n")
            finally:
                proc.stdin.close()
        return
    if args.cmd == "mcp":
        serve(port)
        return
    payload = vars(args).copy()
    if args.cmd in ("review", "simulate", "start"):
        payload["plan"] = json.loads(args.file.read_text(encoding="utf-8-sig"))
    elif args.cmd == "analyze":
        payload.update(csv=args.file.read_text(encoding="utf-8-sig"), name=args.file.name)
    print(json.dumps(invoke(port, args.cmd, payload), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
