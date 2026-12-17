"""MotorWorkbench local Python SDK, CLI, and MCP stdio adapter. Python 3.9+, standard library."""
import argparse
import atexit
from concurrent.futures import Future
from contextlib import contextmanager
import csv
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
import time
import urllib.request
import urllib.error


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def call(port, path, body=None, timeout=60, headers=None):
    if not 1 <= port <= 65535:
        raise ValueError("Specify a valid port (1..65535) or omit --port for auto-discovery")
    data = None if body is None else json.dumps(body, ensure_ascii=False).encode()
    request = urllib.request.Request(f"http://127.0.0.1:{port}/api/{path}", data,
                                     {"Content-Type": "application/json", **(headers or {})})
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


def wait_idle(port, timeout_s=120, on_tick=None, poll_s=0.1, *, read_state=None):
    t0 = time.monotonic()
    while time.monotonic() - t0 < timeout_s:
        s = read_state() if read_state else call(port, "state", timeout=10)
        if not s.get("running") and not s.get("calibrating") and not s.get("debugging"):
            return s
        if on_tick is not None:
            on_tick(s)
        time.sleep(poll_s)
    raise TimeoutError(f"等待台架空闲超时 ({timeout_s}s)")


def summarize_history(hist):
    if not hist:
        return {"samples": 0}
    trq = [x["torque"] for x in hist if x.get("torque") is not None]
    spd = [x["speed"] for x in hist if x.get("speed") is not None]
    amp = [x["phaseA"] for x in hist if x.get("phaseA") is not None]
    ang = [x["angle"] for x in hist if x.get("angle") is not None]
    outv = [x["outMeasV"] for x in hist if x.get("outMeasV") is not None]
    res = {
        "samples": len(hist),
        "torqueNm": [round(min(trq), 3), round(max(trq), 3)] if trq else None,
        "speedRpm": [round(min(spd), 2), round(max(spd), 2)] if spd else None,
        "phaseA": [round(min(amp), 2), round(max(amp), 2)] if amp else None,
        "angleSpanDeg": round(max(ang) - min(ang), 3) if ang else None,
        "brakeV": [round(min(outv), 3), round(max(outv), 3)] if outv else None,
    }
    pairs = [(x["targetTorque"], x["torque"]) for x in hist
             if x.get("targetTorque") is not None and x.get("torque") is not None]
    if pairs and max(abs(a) for a, _ in pairs) > 0.2:
        errs = [b - a for a, b in pairs]
        res["torqueRmsErrNm"] = round(math.sqrt(sum(e * e for e in errs) / len(errs)), 3)
        res["torqueMaxErrNm"] = round(max(abs(e) for e in errs), 3)
    return res


_CSV_ALIASES = {
    "time_s": "t", "motor_cmd": "motorCmd", "target_torque_nm": "targetTorque",
    "dyn200_torque_nm": "torque", "speed_rpm": "speed", "angle_deg": "angle",
    "phase_a": "phaseA", "out_cmd_v": "outCmdV", "out_meas_v": "outMeasV",
    "bus_v": "busV", "bus_a": "busA", "bus_w": "busW", "ntc_c": "ntcC",
    "motor_c": "motorC", "mos_c": "mosC", "locked_brake_v": "lockedBrakeV",
    "global_round": "globalRound", "sent_mode": "sentMode", "sent_motor": "sentMotor",
    "sent_brake_v": "sentBrakeV", "sent_brake_nm": "sentBrakeNm",
    "angle_origin_deg": "angleOrigin", "sent_limit_a": "sentLimitA",
    "control_target_nm": "controlTarget", "actual_current_a": "phaseA",
    "torque_nm": "torque", "coil_c": "motorC", "phase": "thermalPhase",
    "slope_k_per_h": "slopeCPerH", "dyn200_nm": "torque", "target_nm": "targetTorque",
}


def _typed_value(key, value):
    if value == "":
        return None
    if key in ("stage", "fault", "run_id", "angle_source", "sent_mode", "phase"):
        return value
    try:
        return int(value) if value.lstrip("+-").isdigit() else float(value)
    except ValueError:
        return value


def _read_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        if not reader.fieldnames:
            raise ValueError(f"采样文件缺少表头：{path}")
        aliases = [(k, _CSV_ALIASES[k]) for k in reader.fieldnames if k in _CSV_ALIASES]
        for raw in reader:
            if None in raw or None in raw.values():
                raise ValueError(f"采样文件第 {reader.line_num} 行不完整：{path}")
            row = {k: _typed_value(k, v) for k, v in raw.items()}
            for key, alias in aliases:
                row[alias] = row[key]
            if "step" in row:
                row["stepIndex"] = row["step"] - 1 if row["step"] is not None else None
            if "zero_speed_release" in row:
                row["sentZeroCurrent"] = bool(row["zero_speed_release"])
                for key in ("thermalPhase", "slopeCPerH", "fitSinceS"):
                    row.setdefault(key, None)
            yield row


class Bench:
    """Plug-and-play Python SDK for controlling the running MotorWorkbench desktop app."""

    def __init__(self, port=None):
        self.port = port if port else discover_port()
        self._token = None
        self._activity = None
        self._run_id = ""
        self._last_run = {}

    def api(self, path, body=None, timeout=60):
        if not self._activity and body is not None and path in (
                "run/start", "automation/start", "calibrate/start", "calibrate/verify"):
            self._capabilities()
        if self._token:
            return call(self.port, path, body, timeout=timeout,
                        headers={"X-MWB-Agent-Session": self._token})
        return call(self.port, path, body, timeout=timeout)

    def _capabilities(self):
        try:
            caps = self.api("capabilities")
        except ValueError as exc:
            if not isinstance(exc.__cause__, urllib.error.HTTPError) or exc.__cause__.code != 404:
                raise
            caps = {}
        self._token = caps.get("agentSessionToken") if caps.get("authorized") else None
        return caps

    def info(self):
        caps = self._capabilities()
        st = self.state()
        resp = self.api("bench")
        bench = resp.get("bench", resp)
        module = bench.get("jointModule") or {}
        tx = bench.get("transmission") or {}
        context = bench.get("context") or {}
        mode = tx.get("mode") or context.get("mode")
        gearbox = (tx.get("dut") or {}).get("model") or context.get("gearboxName")
        prm = caps.get("settings") or {}
        if st.get("connected") and not prm and caps.get("settingsStatus") != "busy":
            prm = self.params()
        latest = st.get("latest") or {}
        limit = prm.get("motorLimitMa")
        kt = tx.get("effectiveKt")
        amps = limit / 1000.0 if limit is not None else None
        points = len(prm.get("feedforward") or [])
        return {
            "module": module.get("model") or context.get("moduleName"),
            "gearbox": None if mode == "direct" else gearbox,
            "mode": mode, "total_ratio": tx.get("totalRatio"),
            "effective_kt": kt, "kt_origin": tx.get("origin"),
            "rated_nm": tx.get("effectiveRatedTorqueNm", module.get("ratedTorqueNm")),
            "brake_name": context.get("brakeName"), "brake_points": points,
            "current_limit_a": amps, "connected": st.get("connected"),
            "port": st.get("port"), "firmware": st.get("firmware"), "fault": latest.get("fault"),
            "agent_session": bool(caps.get("authorized", st.get("authorized"))),
            # Keep existing scripts and CLI/MCP telemetry keys usable.
            "http_port": self.port, "device": st.get("port") or st.get("ports"),
            "periodMs": st.get("periodMs"), "activePreset": st.get("activePreset"),
            "effectiveKt": kt, "boardCurrentLimitA": amps, "brakeCurvePoints": points,
            "stage": latest.get("stage"), "angleDeg": latest.get("angle"),
            "torqueNm": latest.get("torque"), "phaseA": latest.get("phaseA"),
            "busV": latest.get("busV"), "motorC": latest.get("motorC"), "mosC": latest.get("mosC"),
        }

    def status(self):
        return self.api("state", timeout=10)

    state = status

    def params(self):
        return self.api("params")["params"]

    def _board(self):
        previous_token = self._token
        caps = self._capabilities()
        if previous_token and previous_token != self._token:
            self._token = previous_token
            raise RuntimeError("托管会话已变更或撤销，请先用 info() 重新核对")
        st = self.state()
        if not st.get("connected"):
            raise ValueError(f"台架未连接，请先用 b.connect(device) 连接。可用串口：{st.get('ports', [])}")
        if st.get("running") or st.get("calibrating") or st.get("debugging"):
            raise ValueError("台架活动进行中，请等待收尾完成")
        for key in ("connectionId", "bootId"):
            if key in caps and caps[key] != st[key]:
                raise ValueError("板卡连接已变化，请重新核对")
        return st, self.params(), self.api("axis", {}).get("fixtureKey") or ""

    def connect(self, device):
        # The automation route reuses an existing connection and its grant for the same board.
        result = self.api("automation/connect", {"port": device})
        self._token = None
        return result

    def zero(self):
        self._board()
        z = self.api("zero-torque", {})
        return {"ok": True, "dynZeroMilliNm": z.get("dynZeroMilliNm"),
                "torqueNm": ((z.get("state") or {}).get("latest") or {}).get("torque")}

    def estop(self):
        return self.api("estop", {}, timeout=10)

    def clear(self):
        return self.api("clear-fault", {})

    def stop(self, run_id=""):
        if self._activity == "calibration" and not run_id:
            return self.api("calibrate/stop", {}, timeout=5)
        run_id = run_id or self._run_id
        if run_id:
            return self.api("automation/stop", {"runId": run_id}, timeout=5)
        return self.api("run/stop", {}, timeout=5)

    def _abort(self):
        if not self._activity:
            return
        try:
            result = self.stop()
            if result.get("stopConfirmed") or result.get("stopResult") == "Confirmed":
                return
        except BaseException:
            pass
        try:
            st = self.status()
            active = st.get("running") or st.get("calibrating")
            if not active:
                return
            if self._run_id and st.get("runId") and st.get("runId") != self._run_id:
                return
        except BaseException:
            pass
        try:
            result = self.estop()
            if not result.get("stopConfirmed"):
                raise RuntimeError(result.get("stopMessage", "急停未确认"))
        except BaseException as exc:
            print(f"停机和急停均未确认，请立即核对现场！{exc}", file=sys.stderr)

    @contextmanager
    def _guard(self, activity):
        if self._activity:
            raise RuntimeError("本实例正在运行")
        self._activity = activity
        atexit.register(self._abort)
        try:
            yield
        except BaseException:
            self._abort()
            raise
        finally:
            self._activity = None
            self._run_id = ""
            atexit.unregister(self._abort)

    def _submit(self, path, req):
        try:
            return self.api(path, req)
        except ValueError as exc:
            # An explicit rejection did not start an activity. Never stop another client's run.
            if isinstance(exc.__cause__, urllib.error.HTTPError):
                self._activity = None
            raise

    def _wait(self, timeout_s, on_tick):
        def read_state():
            state = self.status()
            if self._run_id and state.get("runId", self._run_id) != self._run_id:
                self._activity = None
                raise RuntimeError("运行编号已变化，未停止其他试验")
            return state
        return wait_idle(self.port, timeout_s, on_tick, poll_s=0.075, read_state=read_state)

    def _archive(self):
        if self._last_run:
            return self._last_run
        try:
            state = self.status()
        except OSError:
            state = {}
        if state.get("archivePath") or state.get("running") or state.get("runId") or state.get("historyCount"):
            return state
        roots = []
        try:
            cfg = self.api("archive/config", timeout=5)
            if cfg.get("rootDir"):
                roots.append(Path(cfg["rootDir"]))
        except Exception:
            pass
        for env_key in ("MWB_DATA_ROOT", "MWB_TEST_DATA"):
            val = os.environ.get(env_key)
            if val:
                roots.append(Path(val) / "Runs")
                roots.append(Path(val))
        if os.environ.get("LOCALAPPDATA"):
            roots.append(Path(os.environ["LOCALAPPDATA"]) / "MotorWorkbench" / "Runs")
        for r in roots:
            if r.is_dir():
                latest = max(r.glob("*/measurement.csv"), key=lambda p: p.stat().st_mtime_ns, default=None)
                if latest:
                    return {"archivePath": str(latest.parent)}
        return state

    def csv_path(self, run_dir=None):
        """Return a Path for the given run directory, CSV file or last archive, if known."""
        path = run_dir or self._archive().get("archivePath")
        if not path:
            return None
        path = Path(path)
        return path if path.suffix.lower() == ".csv" else path / "measurement.csv"

    def data(self, run_dir=None, *, path=None):
        """All recorded 5 ms rows, with typed CSV columns and SDK sample names."""
        if run_dir is not None and path is not None:
            raise TypeError("Specify either run_dir or path")
        explicit = run_dir if run_dir is not None else path
        if explicit is not None:
            return list(_read_csv(self.csv_path(explicit)))
        archive = self._archive()
        folder = archive.get("archivePath")
        expected = None if archive.get("running") else archive.get("historyCount")
        if folder and not archive.get("running"):
            try:
                rows = list(_read_csv(self.csv_path(folder)))
                if expected is None or len(rows) == expected:
                    return rows
            except (OSError, ValueError, csv.Error):
                pass  # Missing, unfinished or inaccessible local archive. Try the same run over HTTP.
        response = self.api("samples?full=1")
        if archive.get("runId") and response.get("runId", archive["runId"]) != archive["runId"]:
            raise RuntimeError("采样所属试验已变化，请指定原试验的 measurement.csv")
        rows = response["samples"]
        if response.get("full") is False or (expected is not None and len(rows) != expected):
            raise RuntimeError("采样数与上位机原始记录不一致")
        return rows

    samples = data

    def set_current_limit(self, amps):
        """Temporarily update board RAM phase current limit (does NOT write Flash). Returns previous limit in A."""
        st, prm, _ = self._board()
        prev_a = prm["motorLimitMa"] / 1000.0
        self.api("params", {
            "motorLimitMa": int(round(amps * 1000)),
            "connectionId": st["connectionId"],
            "bootId": st["bootId"],
            "expectedDigest": prm["digest"],
            "persist": False,
        })
        return prev_a

    def _verify_request(self, req, timeout, on_tick=None):
        # Verification is a blocking host POST. Keep the caller interruptible on Windows.
        reply = Future()

        def submit():
            try:
                reply.set_result(self.api("calibrate/verify", req, timeout=timeout))
            except BaseException as exc:
                reply.set_exception(exc)

        with self._guard("calibration"):
            worker = threading.Thread(target=submit, daemon=True)
            worker.start()
            while worker.is_alive():
                worker.join(0.075)
                if on_tick and not reply.done():
                    state = self.status()
                    if state.get("calibrating"):
                        on_tick(state)
            try:
                return reply.result()
            except ValueError as exc:
                # The synchronous verification endpoint finishes cleanup before reporting errors.
                if isinstance(exc.__cause__, urllib.error.HTTPError):
                    state = self.status()
                    if state.get("stopResult") != "Unconfirmed":
                        self._activity = None
                raise

    def verify(self, target, current=10.0, speed=20.0, tol=None, timeout=15.0, on_tick=None):
        st, prm, _ = self._board()
        req = {
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "dynDecimals": prm["dynDecimals"], "dynSign": prm["dynSign"],
            "targetNm": target, "currentA": current, "speedRpm": speed,
            "threeLoads": False, "timeoutS": timeout,
        }
        if tol is not None:
            req["toleranceNm"] = tol
        v = self._verify_request(req, 90, on_tick).get("verify", {})
        return {k: v.get(k) for k in ("passed", "status", "targetNm", "avgMeasuredNm", "avgErrorNm", "maxErrorNm", "samples")}

    def calibrate(self, max_nm, current=10.0, speed=20.0, max_v=6.0, step_v=0.5,
                  one_way=False, apply=True, on_tick=None):
        st, prm, _ = self._board()
        req = {
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "dynDecimals": prm["dynDecimals"], "dynSign": prm["dynSign"],
            "maxTorqueNm": max_nm, "currentA": current, "speedRpm": speed,
            "maxMv": int(round(max_v * 1000)), "stepMv": int(round(step_v * 1000)),
            "bidirectional": not one_way, "stopCurrentRatio": 0,
        }
        with self._guard("calibration"):
            self._submit("calibrate/start", req)
            end = self._wait(180, on_tick)
        curve = end.get("scanCurve") or []
        applied = False
        if curve and apply and not end.get("lastError") and end.get("stopConfirmed"):
            self.api("params", {
                "feedforward": curve, "connectionId": st["connectionId"], "bootId": st["bootId"],
                "expectedDigest": self.params()["digest"], "persist": False,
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

    def identify(self, kind="motor", max_a=6.0, lock_v=2.5, slew=6.0, adopt=True):
        st, _, fkey = self._board()
        self._verify_request({
            "connectionId": st["connectionId"], "bootId": st["bootId"],
            "identify": kind, "fixtureKey": fkey,
            "maxA": max_a, "volts": lock_v, "slew": slew, "slip": 0, "trip": 0,
        }, 120)
        ax = self.api("axis", {})
        cand = ax.get("records", {}).get("dynamicResult" if kind == "dynamic" else "motor", {}).get("candidate")
        if cand and (cand.get("kt") or cand.get("stiffness")) and adopt:
            self.api("axis", {
                "fixtureKey": ax.get("fixtureKey", fkey), "kind": kind,
                "select": True, "at": cand["at"], "simulation": False,
            })
        return cand or {"error": "未生成有效辨识结果"}

    def openloop(self, motor_mode, amp, freq, duration, center=0.0, shape="sine",
                 current_limit=10.0, speed_limit=120.0, brake_v=0.0, brake_nm=0.0, on_tick=None):
        brake_mode = "lock_nm" if brake_nm > 0 else ("direct_v" if brake_v > 0 else "off")
        step = {
            "id": "s1", "name": f"openloop-{motor_mode}", "enabled": True,
            "mode": "dual", "durationS": duration,
            "motorMode": motor_mode, "motorShape": shape,
            "motorStart": center, "motorEnd": center,
            "motorAmp": amp, "motorFreqHz": freq, "motorDuty": 0.5,
            "motorCurrentA": current_limit, "motorSpeedLimitRpm": speed_limit,
            "brakeMode": brake_mode, "brakeShape": "const",
            "brakeStart": brake_nm if brake_nm > 0 else brake_v,
            "brakeEnd": brake_nm if brake_nm > 0 else brake_v,
            "brakeAmp": 0.0, "brakeFreqHz": 0.5, "brakeDuty": 0.5,
            "waitForOut1": brake_mode in ("direct_v", "lock_nm"),
            "lockSpeedRpm": 20.0, "lockCurrentA": current_limit,
            "lockTimeoutS": 15.0, "lockMinRpm": 0,
        }
        return self.run_steps([step], name=f"openloop-{motor_mode}", timeout_s=max(45, duration + 30), on_tick=on_tick)

    def stall(self, peak, period, duration, shape="sine", lock_v=2.5,
              current_limit=10.0, servo="auto", sensitivity="balanced", on_tick=None):
        is_sine = shape == "sine"
        step = {
            "id": "s1", "name": f"stall-{shape}", "enabled": True,
            "mode": "sine_stall" if is_sine else "stall", "durationS": duration,
            "stallServo": servo, "sensitivity": sensitivity,
            "stallLockV": lock_v, "stallMaxCurrentA": current_limit,
            "stallShape": shape, "stallStartNm": 0.0, "stallEndNm": 0.0,
            "stallAmpNm": peak, "stallFreqHz": 1.0 / period, "stallDuty": 0.5,
            "sineStallPeakNm": peak, "sineStallPeriodS": period, "sineStallRampAps": 1.0,
        }
        return self.run_steps([step], name=f"stall-{shape}", timeout_s=max(120, duration + 90), on_tick=on_tick)

    def run(self, steps, name="custom-run", repeat_count=1, timeout_s=None, on_tick=None):
        """Run any custom list of step dicts on the real bench with optional live on_tick(state) monitor."""
        st, _, fkey = self._board()
        total_s = sum(float(s.get("durationS", 5.0)) for s in steps) * max(1, repeat_count)
        req = {
            "groups": [{
                "id": "g1", "name": name, "enabled": True,
                "repeatPolicy": "count" if repeat_count > 1 else "once",
                "repeatCount": repeat_count, "repeatDurationS": max(60, total_s),
                "steps": steps,
            }],
            "globalRepeatPolicy": "once", "globalRepeatCount": 1, "globalRepeatDurationS": max(60, total_s),
            "previewOnly": False, "connectionId": st["connectionId"], "bootId": st["bootId"], "fixtureKey": fkey or None,
        }
        with self._guard("trial"):
            started = self._submit("run/start", req)
            self._run_id = started.get("runId", "")
            self._last_run = {}
            end = self._wait(timeout_s or max(60, total_s + 40), on_tick)
        self._last_run = {k: end.get(k) for k in ("archivePath", "historyCount", "runId")}
        self._last_run["runId"] = end.get("runId") or started.get("runId")
        self._last_run["archivePath"] = end.get("archivePath") or started.get("archivePath")
        return {
            "stopResult": end.get("stopResult"),
            "lastError": end.get("lastError"),
            "archivePath": self._last_run["archivePath"],
            **summarize_history(self.data() if end.get("historyCount") != 0 else []),
        }

    run_steps = run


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
        info = Bench(port).info()
        return dict(info, port=port)  # CLI/MCP historically use the HTTP port here.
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
        return Bench(port).zero()
    if name == "verify":
        return Bench(port).verify(args["target"], args.get("current", 10.0), args.get("speed", 20.0),
                                  args.get("tol"), args.get("timeout", 15.0))
    if name == "calibrate":
        return Bench(port).calibrate(args["max_nm"], args.get("current", 10.0), args.get("speed", 20.0),
                                     args.get("max_v", 6.0), args.get("step_v", 0.5),
                                     args.get("one_way", False), not args.get("no_apply", False))
    if name == "identify":
        return Bench(port).identify(args["kind"], args.get("max_a", 6.0), args.get("lock_v", 2.5),
                                    args.get("slew", 6.0), not args.get("no_adopt", False))
    if name == "openloop":
        return Bench(port).openloop(
            args["motor_mode"], args["amp"], args["freq"], args["duration"],
            center=args.get("center", 0.0), shape=args.get("shape", "sine"),
            current_limit=args.get("current_limit", 10.0), speed_limit=args.get("speed_limit", 120.0),
            brake_v=args.get("brake_v", 0.0), brake_nm=args.get("brake_nm", 0.0),
        )
    if name == "stall":
        return Bench(port).stall(
            args["peak"], args["period"], args["duration"],
            shape=args.get("shape", "sine"), lock_v=args.get("lock_v", 2.5),
            current_limit=args.get("current_limit", 10.0),
            servo=args.get("servo", "auto"), sensitivity=args.get("sensitivity", "balanced"),
        )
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
