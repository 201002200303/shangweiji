"""MotorWorkbench local CLI and MCP stdio adapter. Python 3.9+, standard library."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import urllib.request
import urllib.error


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def call(port, path, body=None):
    if not 1 <= port <= 65535:
        raise ValueError("Specify the port displayed in the experiment library")
    data = None if body is None else json.dumps(body, ensure_ascii=False).encode()
    request = urllib.request.Request(f"http://127.0.0.1:{port}/api/{path}", data,
                                     {"Content-Type": "application/json"})
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    try:
        with opener.open(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        raise ValueError(json.load(exc).get("error", str(exc))) from exc


def invoke(port, name, args):
    if name in ("modules","bench","capabilities"):
        return call(port,name)
    if name == "status":
        state = call(port, "state")
        return {k: state.get(k) for k in (
            "version", "connected", "port", "connectionId", "bootId", "firmware", "running",
            "runId", "status", "runElapsedS", "runTotalS", "lastError", "motionBlock",
            "stopResult", "stopMessage", "archivePath", "analysisStatus", "hasReport", "envelope",
            "authorized", "activity", "modeMask", "periodMs", "supportsStall", "channels", "latest",
            "transport", "calibrating", "debugging", "stopConfirmed", "lockStage", "lockedBrakeV")}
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
        return call(port, "automation/connect", {"port": args["device"]})
    if name == "start":
        return call(port, "automation/start", args["plan"])
    if name == "stop":
        return call(port, "automation/stop", {"runId": args["runId"]})
    if name == "analyze":
        result = call(port, "experiments/analyze", {k: args[k] for k in ("csv", "peak", "period", "name")})
        return {k: result[k] for k in ("folder", "metrics")}
    raise ValueError("Unknown tool")


TOOLS = {
    "capabilities": ("Read supported modes, board RAM limits, calibration, fixture and optional grant limits", {}),
    "modules": ("List joint modules and sources", {}),
    "bench": ("Read fixture, recommendations and encoder", {}),
    "status": ("Read run identity, progress, stop outcome and archive location", {}),
    "packages": ("List installed experiment definitions, parameter defaults and digests", {}),
    "review": ("Read-only preflight. Supply id, digest, values, checkOnly and simulate in plan", {"plan": "object"}),
    "simulate": ("Start an isolated virtual run only", {"plan": "object"}),
    "connect": ("Connect the specified board serial port or virtual", {"device":"string"}),
    "start": ("Run an authorized package. Include connectionId and bootId from the reviewed board in plan", {"plan":"object"}),
    "stop": ("Request stop of the specified running trial and return confirmation", {"runId": "string"}),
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
    parser.add_argument("--port", required=True, type=int)
    sub = parser.add_subparsers(dest="cmd", required=True)
    for name in ("packages", "status", "modules", "bench", "capabilities", "mcp"):
        sub.add_parser(name)
    sub.add_parser("connect").add_argument("device")
    for name in ("review", "simulate", "start"):
        sub.add_parser(name).add_argument("file", type=Path)
    sub.add_parser("stop").add_argument("runId")
    sub.add_parser("host").add_argument("exe", type=Path)
    analyze = sub.add_parser("analyze")
    analyze.add_argument("file", type=Path)
    analyze.add_argument("--peak", required=True, type=float)
    analyze.add_argument("--period", required=True, type=float)
    args = parser.parse_args()
    if not 1 <= args.port <= 65535:
        parser.error("port must be 1..65535")
    if args.cmd == "mcp":
        serve(args.port)
        return
    if args.cmd == "host":
        with subprocess.Popen([str(args.exe.resolve()), "--headless", f"--port={args.port}"],
                              stdin=subprocess.PIPE) as proc:
            try:
                input("Offline host. Press Enter after stopping trials to close.\n")
            finally:
                proc.stdin.close()
        return
    payload = vars(args).copy()
    if args.cmd in ("review", "simulate", "start"):
        payload["plan"] = json.loads(args.file.read_text(encoding="utf-8-sig"))
    elif args.cmd == "analyze":
        payload.update(csv=args.file.read_text(encoding="utf-8-sig"), name=args.file.name)
    print(json.dumps(invoke(args.port, args.cmd, payload), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
