#!/usr/bin/env python3
"""TASK-2506: arnés lanzador de 4–16 farmhands sintéticos concurrentes.

Prepara laboratorios aislados (host + N farmhands) con SMAPI en modo headless,
lanza las instancias, recoge métricas de carga de checkpoints/rollover desde
el log de SMAPI y la API de admin, y escribe un informe en docs/verifications/.

No modifica partidas reales ni Mods/ principal. Por defecto hace dry-run.

Uso:
  python3 scripts/synthetic_farmhands_harness.py --dry-run --farmhands 4
  python3 scripts/synthetic_farmhands_harness.py --farmhands 8 --game-dir ... --save-source ...
"""
from __future__ import annotations

import argparse
import json
import os
import re
import secrets
import shutil
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass, asdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

DEFAULT_GAME_DIR = Path.home() / ".local/share/Steam/steamapps/common/Stardew Valley"
DEFAULT_LAB_ROOT = Path("/tmp/p4e-load-lab")
DEFAULT_ADMIN_BASE_PORT = 18090
DEFAULT_BRIDGE_BASE_PORT = 25555
DEFAULT_DISPLAY_BASE = 90
FARMHAND_COUNTS = (4, 8, 12, 16)


@dataclass
class InstanceSpec:
    name: str
    display: int
    admin_port: int
    bridge_port: int
    is_host: bool


@dataclass
class HarnessConfig:
    farmhands: int
    game_dir: Path
    save_source: Path
    lab_root: Path
    save_name: str
    admin_base_port: int = DEFAULT_ADMIN_BASE_PORT
    bridge_base_port: int = DEFAULT_BRIDGE_BASE_PORT
    display_base: int = DEFAULT_DISPLAY_BASE
    with_nitv: bool = False
    enable_test_commands: bool = True
    allow_unverified_game_version: bool = True
    checkpoint_interval_minutes: int = 0
    dry_run: bool = True


def validate_farmhand_count(count: int) -> int:
    if count not in FARMHAND_COUNTS:
        raise ValueError(f"farmhands debe ser uno de {FARMHAND_COUNTS}, recibido: {count}")
    return count


def build_instance_specs(count: int, *, display_base: int = DEFAULT_DISPLAY_BASE,
                         admin_base_port: int = DEFAULT_ADMIN_BASE_PORT,
                         bridge_base_port: int = DEFAULT_BRIDGE_BASE_PORT) -> list[InstanceSpec]:
    validate_farmhand_count(count)
    specs = [InstanceSpec("host", display_base, admin_base_port, bridge_base_port, True)]
    for i in range(1, count + 1):
        specs.append(InstanceSpec(
            name=f"fh{i:02d}",
            display=display_base + i,
            admin_port=admin_base_port + i,
            bridge_port=bridge_base_port + i,
            is_host=False,
        ))
    return specs


def build_pelican_config(*, is_host: bool, save_name: str, admin_port: int,
                         farmhands: int, enable_test_commands: bool,
                         allow_unverified_game_version: bool,
                         checkpoint_interval_minutes: int) -> dict[str, Any]:
    return {
        "RequireClientMod": False,
        "RequirePairingWhitelist": False,
        "RequiredClientMods": [],
        "FarmSlotCount": max(4, farmhands),
        "MaxConcurrentPlayers": max(4, farmhands),
        "AdminApiPort": admin_port,
        "AdminApiToken": secrets.token_hex(24),
        "AdminApiBindAllInterfaces": False,
        "AgentHost": is_host,
        "AutoHostSaveName": save_name if is_host else "",
        "RestartExitsProcess": False,
        "HeadlessRendering": True,
        "AutoResolveHostEvents": True,
        "CheckpointIntervalMinutes": checkpoint_interval_minutes,
        "BackupRetentionDays": 0,
        "EnableTestCommands": enable_test_commands,
        "AllowUnverifiedGameVersion": allow_unverified_game_version,
    }


def build_bridge_config(port: int, captures_dir: str) -> dict[str, Any]:
    return {
        "Host": "127.0.0.1",
        "Port": port,
        "CapturesDir": captures_dir,
        "AutoPauseOnPanic": False,
        "DevShortcuts": False,
        "DisablePauseWhenOutOfFocus": True,
        "CaptureMode": "region",
        "CaptureMaxWorkingSetMiB": 0,
        "CaptureRetentionCount": 30,
    }


METRIC_PATTERNS = {
    "checkpoint_created": re.compile(r"checkpoint\.created", re.I),
    "backup_created": re.compile(r"backup\.created", re.I),
    "xml_bytes": re.compile(r"xmlBytes=(\d+)", re.I),
    "total_ms": re.compile(r"totalMs=([0-9.]+)", re.I),
    "longest_tick_ms": re.compile(r"longestTickMs=([0-9.]+)", re.I),
    "clone_ms": re.compile(r"cloneMs=([0-9.]+)", re.I),
    "farmhands": re.compile(r"farmhands=(\d+)", re.I),
    "nitv_creatures": re.compile(r"nitvCreatures=(\d+)", re.I),
}


def extract_metric_lines(lines: list[str]) -> list[dict[str, Any]]:
    metrics = []
    for line in lines:
        if not (METRIC_PATTERNS["checkpoint_created"].search(line) or METRIC_PATTERNS["backup_created"].search(line)
                or "p4e_load_metrics" in line.lower() or "Métricas de carga" in line):
            continue
        row: dict[str, Any] = {"raw": line.rstrip()}
        for key, pat in METRIC_PATTERNS.items():
            m = pat.search(line)
            if m and m.lastindex:
                val = m.group(1)
                row[key] = float(val) if "." in val else int(val)
        metrics.append(row)
    return metrics


def summarize_metrics(rows: list[dict[str, Any]]) -> dict[str, Any]:
    def nums(key: str) -> list[float]:
        vals = []
        for r in rows:
            v = r.get(key)
            if isinstance(v, (int, float)):
                vals.append(float(v))
        return vals

    summary: dict[str, Any] = {"samples": len(rows)}
    for key in ("xml_bytes", "total_ms", "longest_tick_ms", "clone_ms", "farmhands", "nitv_creatures"):
        values = nums(key)
        if not values:
            continue
        summary[key] = {
            "min": min(values),
            "max": max(values),
            "avg": sum(values) / len(values),
            "last": values[-1],
        }
    return summary


def api_get_json(url: str, token: str, timeout: float = 5.0) -> Any:
    req = urllib.request.Request(url, headers={"Authorization": f"Bearer {token}", "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8", errors="replace"))


def collect_host_events(admin_port: int, token: str) -> list[dict[str, Any]]:
    try:
        data = api_get_json(f"http://127.0.0.1:{admin_port}/api/v1/host/events?limit=200", token)
    except Exception:
        return []
    if isinstance(data, list):
        return [r for r in data if isinstance(r, dict)]
    if isinstance(data, dict):
        for key in ("events", "items", "data"):
            v = data.get(key)
            if isinstance(v, list):
                return [r for r in v if isinstance(r, dict)]
    return []


def render_report(config: HarnessConfig, specs: list[InstanceSpec], metrics: list[dict[str, Any]],
                  summary: dict[str, Any], events: list[dict[str, Any]]) -> str:
    now = datetime.now(timezone.utc).isoformat()
    lines = [
        f"# Informe de arnés de carga sintética — {config.farmhands} farmhands",
        "",
        f"- Fecha UTC: {now}",
        f"- Modo: {'dry-run' if config.dry_run else 'ejecución'}",
        f"- Save: `{config.save_name}`",
        f"- NITV: {'sí' if config.with_nitv else 'no'}",
        f"- Instancias: {len(specs)} (1 host + {config.farmhands} farmhands)",
        "",
        "## Instancias",
        "",
        "| nombre | display | admin | bridge | rol |",
        "|---|---:|---:|---:|---|",
    ]
    for s in specs:
        lines.append(f"| {s.name} | :{s.display} | {s.admin_port} | {s.bridge_port} | {'host' if s.is_host else 'farmhand'} |")
    lines += ["", "## Resumen de métricas", "", "```json", json.dumps(summary, indent=2, ensure_ascii=False), "```", ""]
    lines += ["## Muestras", ""]
    if not metrics:
        lines.append("_Sin muestras recolectadas._")
    else:
        lines.append("| tipo | xmlBytes | totalMs | longestTickMs | cloneMs | farmhands | nitv |")
        lines.append("|---|---:|---:|---:|---:|---:|---:|")
        for r in metrics[-50:]:
            lines.append(
                f"| {r.get('kind', r.get('checkpoint_created', 'metric'))} | {r.get('xml_bytes', '')} | "
                f"{r.get('total_ms', '')} | {r.get('longest_tick_ms', '')} | {r.get('clone_ms', '')} | "
                f"{r.get('farmhands', '')} | {r.get('nitv_creatures', '')} |"
            )
    lines += ["", "## Eventos relevantes", ""]
    relevant = [e for e in events if str(e.get('type', '')).startswith(('checkpoint.', 'backup.', 'host.'))]
    if not relevant:
        lines.append("_Sin eventos relevantes recolectados._")
    else:
        for e in relevant[-40:]:
            lines.append(f"- `{e.get('type')}` {json.dumps(e.get('data', e), ensure_ascii=False)[:240]}")
    lines.append("")
    return "\n".join(lines)


def _copy_game_tree(src: Path, dst: Path) -> None:
    dst.mkdir(parents=True, exist_ok=True)
    for entry in src.iterdir():
        base = entry.name
        if base in {"Mods", "Saves", "ErrorLogs", "Logs", "Content", "Content (unpacked)"}:
            continue
        target = dst / base
        if entry.is_dir():
            shutil.copytree(entry, target, symlinks=True, dirs_exist_ok=True)
        else:
            shutil.copy2(entry, target)
    for link_name in ("Content", "Content (unpacked)"):
        src_link = src / link_name
        if src_link.exists():
            dst_link = dst / link_name
            if dst_link.exists() or dst_link.is_symlink():
                if dst_link.is_dir() and not dst_link.is_symlink():
                    shutil.rmtree(dst_link)
                else:
                    dst_link.unlink()
            dst_link.symlink_to(src_link)
    (dst / "ErrorLogs").mkdir(exist_ok=True)
    (dst / "Logs").mkdir(exist_ok=True)


def prepare_instance(spec: InstanceSpec, cfg: HarnessConfig) -> Path:
    inst = cfg.lab_root / spec.name
    if inst.exists():
        shutil.rmtree(inst)
    (inst / "home").mkdir(parents=True)
    (inst / "xdg/config").mkdir(parents=True)
    (inst / "xdg/data").mkdir(parents=True)
    (inst / "xdg/cache").mkdir(parents=True)
    (inst / "captures").mkdir(parents=True)
    (inst / "logs").mkdir(parents=True)
    game = inst / "game"
    _copy_game_tree(cfg.game_dir, game)
    shutil.copytree(cfg.game_dir / "Mods", game / "Mods", symlinks=True, dirs_exist_ok=True)
    if not cfg.with_nitv:
        for mod in ("[Gen]NatureInTheValley", "[NITV] SH's Wild Animals In The Valley", "Pelican4Ever.NITVCompat"):
            p = game / "Mods" / mod
            if p.exists():
                shutil.rmtree(p)
    for f in ("data/device_key.json", "data/client_token.json"):
        p = game / "Mods/Pelican4Ever" / f
        if p.exists():
            p.unlink()
    (game / "Mods/SMAPI-config.json").write_text(json.dumps({"ListenForConsoleInput": True}, indent=2))
    bridge_cfg = build_bridge_config(spec.bridge_port, str(inst / "captures"))
    (game / "Mods/Dr4coVoyagerBridge/config.json").write_text(json.dumps(bridge_cfg, indent=2))
    pel_cfg = build_pelican_config(
        is_host=spec.is_host, save_name=cfg.save_name, admin_port=spec.admin_port,
        farmhands=cfg.farmhands, enable_test_commands=cfg.enable_test_commands,
        allow_unverified_game_version=cfg.allow_unverified_game_version,
        checkpoint_interval_minutes=cfg.checkpoint_interval_minutes,
    )
    (game / "Mods/Pelican4Ever/config.json").write_text(json.dumps(pel_cfg, indent=2))
    (inst / "pelican_admin.json").write_text(json.dumps({"port": spec.admin_port, "token": pel_cfg["AdminApiToken"]}))
    if spec.is_host:
        saves = inst / "xdg/config/StardewValley/Saves"
        saves.mkdir(parents=True, exist_ok=True)
        shutil.copytree(cfg.save_source, saves / cfg.save_name, dirs_exist_ok=True)
    return inst


def start_instance(spec: InstanceSpec, inst: Path) -> dict[str, Any]:
    fifo = inst / "console.fifo"
    if fifo.exists():
        fifo.unlink()
    os.mkfifo(fifo)
    fifo_fd = os.open(fifo, os.O_RDWR | os.O_NONBLOCK)
    xvfb_log = open(inst / "logs/xvfb.log", "ab")
    xvfb = subprocess.Popen(
        ["Xvfb", f":{spec.display}", "-screen", "0", "1280x800x24", "-nolisten", "tcp", "-noreset"],
        stdout=xvfb_log, stderr=subprocess.STDOUT,
    )
    time.sleep(1)
    smapi_log = open(inst / "logs/smapi.log", "ab")
    env = os.environ.copy()
    env.update({
        "HOME": str(inst / "home"),
        "XDG_CONFIG_HOME": str(inst / "xdg/config"),
        "XDG_DATA_HOME": str(inst / "xdg/data"),
        "XDG_CACHE_HOME": str(inst / "xdg/cache"),
        "DISPLAY": f":{spec.display}",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    })
    smapi = subprocess.Popen(
        ["./StardewModdingAPI"],
        cwd=str(inst / "game"),
        stdin=open(fifo, "rb", buffering=0),
        stdout=smapi_log,
        stderr=subprocess.STDOUT,
        env=env,
    )
    (inst / "smapi.pid").write_text(str(smapi.pid))
    (inst / "xvfb.pid").write_text(str(xvfb.pid))
    return {"smapi": smapi, "xvfb": xvfb, "fifo_fd": fifo_fd, "smapi_log": smapi_log, "xvfb_log": xvfb_log}


def stop_instance(proc: dict[str, Any]) -> None:
    for key in ("smapi", "xvfb"):
        p = proc.get(key)
        if not p:
            continue
        try:
            p.terminate()
        except Exception:
            pass
    for key in ("smapi", "xvfb"):
        p = proc.get(key)
        if not p:
            continue
        try:
            p.wait(timeout=5)
        except Exception:
            try:
                p.kill()
            except Exception:
                pass
    for key in ("smapi_log", "xvfb_log"):
        f = proc.get(key)
        try:
            f and f.close()
        except Exception:
            pass
    fd = proc.get("fifo_fd")
    if fd is not None:
        try:
            os.close(fd)
        except Exception:
            pass


def send_console_command(inst: Path, command: str) -> None:
    fifo = inst / "console.fifo"
    if not fifo.exists():
        return
    with open(fifo, "w", encoding="utf-8", buffering=1) as f:
        f.write(command.rstrip() + "\n")


def wait_for_log(inst: Path, pattern: str, timeout_s: float) -> bool:
    rx = re.compile(pattern)
    log = inst / "logs/smapi.log"
    deadline = time.time() + timeout_s
    pos = 0
    while time.time() < deadline:
        if log.exists():
            data = log.read_text(errors="replace")
            if rx.search(data[pos:]):
                return True
            pos = len(data)
        time.sleep(2)
    return False


def collect_metrics_from_logs(inst: Path) -> list[dict[str, Any]]:
    log = inst / "logs/smapi.log"
    if not log.exists():
        return []
    return extract_metric_lines(log.read_text(errors="replace").splitlines())


def parse_args(argv: list[str]) -> argparse.Namespace:
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--farmhands", type=int, default=4, choices=list(FARMHAND_COUNTS))
    p.add_argument("--game-dir", type=Path, default=DEFAULT_GAME_DIR)
    p.add_argument("--save-source", type=Path, required=False)
    p.add_argument("--save-name", default=None)
    p.add_argument("--lab-root", type=Path, default=DEFAULT_LAB_ROOT)
    p.add_argument("--with-nitv", action="store_true")
    p.add_argument("--checkpoint-interval-minutes", type=int, default=0)
    p.add_argument("--dry-run", action="store_true", default=True)
    p.add_argument("--run", action="store_true", help="Ejecuta el laboratorio (desactiva dry-run).")
    p.add_argument("--max-runtime-s", type=int, default=900)
    p.add_argument("--report", type=Path, default=None)
    return p.parse_args(argv)


def main(argv: list[str]) -> int:
    args = parse_args(argv)
    dry_run = not args.run
    if args.save_source is None:
        args.save_source = Path("/missing/save-source")
    save_name = args.save_name or args.save_source.name
    cfg = HarnessConfig(
        farmhands=args.farmhands,
        game_dir=args.game_dir,
        save_source=args.save_source,
        lab_root=args.lab_root / f"{datetime.now().strftime('%Y%m%dT%H%M%S')}-fh{args.farmhands}",
        save_name=save_name,
        with_nitv=args.with_nitv,
        checkpoint_interval_minutes=args.checkpoint_interval_minutes,
        dry_run=dry_run,
    )
    specs = build_instance_specs(cfg.farmhands)

    if dry_run:
        report = render_report(cfg, specs, [], {"samples": 0, "note": "dry-run"}, [])
        out = args.report or (Path("docs/verifications") / f"load-harness-dryrun-fh{cfg.farmhands}.md")
        if out:
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_text(report)
            print(f"dry-run: informe escrito en {out}")
        print(json.dumps({"farmhands": cfg.farmhands, "instances": [asdict(s) for s in specs], "lab_root": str(cfg.lab_root)}, indent=2))
        return 0

    if not cfg.game_dir.exists():
        print(f"game-dir no existe: {cfg.game_dir}", file=sys.stderr)
        return 2
    if not cfg.save_source.exists():
        print(f"save-source no existe: {cfg.save_source}", file=sys.stderr)
        return 2

    cfg.lab_root.mkdir(parents=True, exist_ok=True)
    procs: dict[str, dict[str, Any]] = {}
    try:
        for spec in specs:
            inst = prepare_instance(spec, cfg)
            procs[spec.name] = start_instance(spec, inst)
            print(f"started {spec.name} display=:{spec.display} admin={spec.admin_port}")
        host_inst = cfg.lab_root / "host"
        wait_for_log(host_inst, r"Game loaded|Context: loaded save|Pelican 4Ever", timeout_s=240)
        deadline = time.time() + args.max_runtime_s
        while time.time() < deadline:
            time.sleep(15)
            send_console_command(host_inst, "p4e_load_metrics")
        metrics = collect_metrics_from_logs(host_inst)
        admin = json.loads((host_inst / "pelican_admin.json").read_text())
        events = collect_host_events(int(admin["port"]), str(admin["token"]))
        summary = summarize_metrics(metrics)
        report = render_report(cfg, specs, metrics, summary, events)
        out = args.report or (Path("docs/verifications") / f"load-harness-fh{cfg.farmhands}-{datetime.now().strftime('%Y%m%d')}.md")
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(report)
        print(f"informe: {out}")
        return 0
    finally:
        for proc in procs.values():
            stop_instance(proc)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
