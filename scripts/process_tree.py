#!/usr/bin/env python3
"""Run a child command in its own process group and stop the whole tree on timeout."""

from __future__ import annotations

import contextlib
import ctypes
import math
import os
import signal
import subprocess
import sys
import threading
import time
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Sequence

STOP_GRACE_SECONDS = 2.0
DRAIN_TIMEOUT_SECONDS = 2.0
TASKKILL_TIMEOUT_SECONDS = 15.0

_WIN32_SYNCHRONIZE = 0x00100000
_WIN32_WAIT_OBJECT_0 = 0x00000000
_WIN32_ERROR_INVALID_PARAMETER = 87


@dataclass(frozen=True)
class ProcessTreeResult:
    """Outcome of one timed process-tree execution."""

    exit_code: int | None
    stdout: str
    stderr: str
    timed_out: bool


class ActiveProcessRegistry:
    """Tracks active child process trees so interrupts stop every running step."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._cancelled = threading.Event()
        self._processes: set[subprocess.Popen[str] | subprocess.Popen[bytes]] = set()

    @property
    def cancelled(self) -> bool:
        return self._cancelled.is_set()

    def register(self, process: subprocess.Popen[str] | subprocess.Popen[bytes]) -> bool:
        """Register ``process`` unless already cancelled; return False when cancelled."""
        with self._lock:
            if self._cancelled.is_set():
                return False
            self._processes.add(process)
            return True

    def unregister(self, process: subprocess.Popen[str] | subprocess.Popen[bytes]) -> None:
        with self._lock:
            self._processes.discard(process)

    def cancel(self, *, grace_seconds: float | None = None) -> None:
        """Mark cancelled and stop every registered process tree."""
        with self._lock:
            self._cancelled.set()
            active = list(self._processes)
        if len(active) <= 1:
            for process in active:
                stop_process_tree(process, grace_seconds=grace_seconds)
            return
        threads = [
            threading.Thread(
                target=stop_process_tree,
                args=(process,),
                kwargs={"grace_seconds": grace_seconds},
            )
            for process in active
        ]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()


def _decode_output(data: str | bytes | None) -> str:
    if data is None:
        return ""
    if isinstance(data, bytes):
        return data.decode("utf-8", errors="replace")
    return data


def _posix_pid_is_terminated(pid: int) -> bool:
    if sys.platform == "win32":
        return True
    else:  # noqa: RET505 - mypy --platform win32 requires an else branch for warn_unreachable.
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            return True
        except PermissionError:
            return False

        # A terminated child awaiting reap stays visible to os.kill(pid, 0) as a zombie ('Z').
        proc_stat = Path(f"/proc/{pid}/stat")
        if proc_stat.is_file():
            try:
                content = proc_stat.read_text(encoding="utf-8", errors="replace")
            except OSError:
                return True
            closing = content.rfind(")")
            if closing != -1:
                fields = content[closing + 1 :].split()
                if fields and fields[0] in ("Z", "X"):
                    return True
            return False

        try:
            completed = subprocess.run(  # noqa: S603 - fixed POSIX utility with integer PID.
                ["ps", "-o", "stat=", "-p", str(pid)],  # noqa: S607 - POSIX utility.
                stdin=subprocess.DEVNULL,
                capture_output=True,
                text=True,
                check=False,
                timeout=5,
            )
        except (OSError, subprocess.TimeoutExpired):
            return False
        state = (completed.stdout or "").strip()
        return not state or state.startswith("Z")


def wait_for_process_exit(pid: int, *, timeout_seconds: float = DRAIN_TIMEOUT_SECONDS) -> bool:
    """Return True if ``pid`` has terminated within ``timeout_seconds`` (accepting POSIX zombies)."""
    if sys.platform == "win32":
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
        kernel32.OpenProcess.restype = ctypes.c_void_p
        kernel32.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
        kernel32.WaitForSingleObject.restype = ctypes.c_uint32
        kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
        kernel32.CloseHandle.restype = ctypes.c_int

        handle = kernel32.OpenProcess(_WIN32_SYNCHRONIZE, 0, pid)
        if not handle:
            return ctypes.get_last_error() == _WIN32_ERROR_INVALID_PARAMETER
        try:
            wait_ms = max(0, int(timeout_seconds * 1000))
            return int(kernel32.WaitForSingleObject(handle, wait_ms)) == _WIN32_WAIT_OBJECT_0
        finally:
            kernel32.CloseHandle(handle)
    else:
        deadline = time.monotonic() + max(0.0, timeout_seconds)
        while True:
            if _posix_pid_is_terminated(pid):
                return True
            remaining = deadline - time.monotonic()
            if remaining <= 0.0:
                return False
            time.sleep(min(0.02, remaining))


def close_pipes(process: subprocess.Popen[str] | subprocess.Popen[bytes]) -> None:
    """Close open pipes without deadlocking on active Windows reader threads."""
    stdin = process.stdin
    if stdin is not None and not stdin.closed:
        with contextlib.suppress(OSError):
            stdin.close()
    for stream, thread_attr in (
        (process.stdout, "stdout_thread"),
        (process.stderr, "stderr_thread"),
    ):
        if stream is None or stream.closed:
            continue
        if sys.platform == "win32":
            # On Windows, Popen._communicate reads pipes on daemon threads that hold
            # the BufferedReader lock while blocked; closing from here would deadlock.
            reader: object = getattr(process, thread_attr, None)
            if isinstance(reader, threading.Thread) and reader.is_alive():
                continue
        with contextlib.suppress(OSError):
            stream.close()


def _wait_group_exit(pgid: int, timeout_seconds: float) -> None:
    if sys.platform != "win32":
        deadline = time.monotonic() + max(0.0, timeout_seconds)
        with contextlib.suppress(ProcessLookupError, PermissionError):
            while True:
                os.killpg(pgid, 0)
                remaining = deadline - time.monotonic()
                if remaining <= 0.0:
                    return
                time.sleep(min(0.01, remaining))


def stop_process_tree(
    process: subprocess.Popen[str] | subprocess.Popen[bytes],
    *,
    grace_seconds: float | None = None,
) -> None:
    """Stop ``process`` and every child in its session or process tree."""
    if sys.platform == "win32":
        with contextlib.suppress(OSError, subprocess.TimeoutExpired):
            subprocess.run(  # noqa: S603 - fixed Windows utility with numeric process ID.
                ["taskkill", "/F", "/T", "/PID", str(process.pid)],  # noqa: S607 - Windows utility.
                stdin=subprocess.DEVNULL,
                capture_output=True,
                check=False,
                timeout=TASKKILL_TIMEOUT_SECONDS,
            )
        if process.poll() is None:
            with contextlib.suppress(OSError):
                process.kill()
        with contextlib.suppress(subprocess.TimeoutExpired):
            process.wait(timeout=DRAIN_TIMEOUT_SECONDS)
    else:
        resolved_grace = STOP_GRACE_SECONDS if grace_seconds is None else grace_seconds
        effective_grace = (
            resolved_grace if math.isfinite(resolved_grace) and resolved_grace > 0.0 else 0.0
        )
        deadline = time.monotonic() + effective_grace
        try:
            if effective_grace > 0.0:
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.wait(timeout=max(0.0, deadline - time.monotonic()))
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                else:
                    # The leader may exit while a child or grandchild in the same
                    # group stays alive and holds an output pipe open (#257).
                    while True:
                        os.killpg(process.pid, 0)
                        remaining = deadline - time.monotonic()
                        if remaining <= 0.0:
                            os.killpg(process.pid, signal.SIGKILL)
                            break
                        time.sleep(min(0.05, remaining))
            else:
                os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        except PermissionError:
            if process.poll() is None:
                with contextlib.suppress(OSError):
                    process.kill()

        with contextlib.suppress(subprocess.TimeoutExpired):
            process.wait(timeout=DRAIN_TIMEOUT_SECONDS)
        _wait_group_exit(process.pid, DRAIN_TIMEOUT_SECONDS)


def run_process_tree(
    command: str | Sequence[str],
    *,
    cwd: Path,
    timeout_seconds: float,
    shell: bool = False,
    grace_seconds: float | None = None,
    registry: ActiveProcessRegistry | None = None,
) -> ProcessTreeResult:
    """Run ``command`` with closed stdin and stop its process tree at ``timeout_seconds``."""
    if not math.isfinite(timeout_seconds) or timeout_seconds <= 0.0:
        raise ValueError(f"timeout_seconds must be positive and finite, got {timeout_seconds!r}")
    if registry is not None and registry.cancelled:
        return ProcessTreeResult(exit_code=None, stdout="", stderr="", timed_out=False)

    creationflags = 0
    if sys.platform == "win32":
        creationflags = subprocess.CREATE_NEW_PROCESS_GROUP
    process = subprocess.Popen(  # noqa: S603 - caller supplies a validated command and shell flag.
        command,
        cwd=str(cwd),
        shell=shell,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=creationflags,
        start_new_session=sys.platform != "win32",
    )
    if registry is not None and not registry.register(process):
        stop_process_tree(process, grace_seconds=0.0)
        close_pipes(process)
        return ProcessTreeResult(exit_code=None, stdout="", stderr="", timed_out=False)

    try:
        stdout, stderr = process.communicate(timeout=timeout_seconds)
    except subprocess.TimeoutExpired as timeout_error:
        stop_process_tree(process, grace_seconds=grace_seconds)
        try:
            drained_out, drained_err = process.communicate(timeout=DRAIN_TIMEOUT_SECONDS)
        except subprocess.TimeoutExpired as drain_error:
            close_pipes(process)
            drained_out = _decode_output(drain_error.stdout or timeout_error.stdout)
            drained_err = _decode_output(drain_error.stderr or timeout_error.stderr)
        return ProcessTreeResult(
            exit_code=None,
            stdout=_decode_output(drained_out),
            stderr=_decode_output(drained_err),
            timed_out=True,
        )
    except BaseException:
        stop_process_tree(process, grace_seconds=0.0)
        close_pipes(process)
        raise
    finally:
        if registry is not None:
            registry.unregister(process)

    return ProcessTreeResult(
        exit_code=process.returncode,
        stdout=_decode_output(stdout),
        stderr=_decode_output(stderr),
        timed_out=False,
    )
