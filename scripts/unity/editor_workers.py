"""Observe only the Unity child editors of our Windows EditMode run."""

from __future__ import annotations

import ctypes
from ctypes import wintypes


class ProcessEntry(ctypes.Structure):
    # PROCESSENTRY32W in tlhelp32.h
    _fields_ = [
        ("size", wintypes.DWORD),
        ("usage", wintypes.DWORD),
        ("pid", wintypes.DWORD),
        ("heap", ctypes.c_size_t),
        ("module", wintypes.DWORD),
        ("threads", wintypes.DWORD),
        ("parent", wintypes.DWORD),
        ("priority", wintypes.LONG),
        ("flags", wintypes.DWORD),
        ("image", ctypes.c_wchar * 260),
    ]


class EditorWorkers:
    """Hold read-only process handles so the worker exit codes survive editor shutdown."""

    def __init__(self, kernel: ctypes.CDLL, parent: int) -> None:
        self.kernel = kernel
        kernel.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
        kernel.OpenProcess.restype = ctypes.c_void_p
        self.parent = parent
        editor = kernel.OpenProcess(0x1000, False, parent)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not editor:
            raise OSError("Could not observe the Unity editor.")
        self.editor = ctypes.c_void_p(editor)
        self.workers: dict[int, ctypes.c_void_p] = {}
        self.born_by: dict[int, int] = {}
        self._confirm: dict[int, int] = {}

    def _clock(self) -> int:
        now = wintypes.FILETIME()
        self.kernel.GetSystemTimePreciseAsFileTime(ctypes.byref(now))
        return (now.dwHighDateTime << 32) | now.dwLowDateTime

    def sample(self) -> None:
        before = self._clock()
        snapshot = self.kernel.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS
        if snapshot == ctypes.c_void_p(-1).value:
            raise OSError("Could not enumerate Unity import workers.")
        handle = ctypes.c_void_p(snapshot)
        try:
            after = self._clock()
            fresh: dict[int, int] = {}
            row = ProcessEntry()
            row.size = ctypes.sizeof(row)
            found = self.kernel.Process32FirstW(handle, ctypes.byref(row))
            if not found:
                raise OSError("Could not read the Unity process snapshot.")
            while found:
                if row.parent == self.parent and row.image.lower() == "unity.exe":
                    pid = row.pid
                    if pid in self._confirm:
                        # The retained process appeared again. It could have started during the first snapshot.
                        self.born_by[pid] = self._confirm[pid]
                    elif pid not in self.workers:
                        first = pid not in self.born_by
                        self.born_by.setdefault(pid, before)
                        child = self.kernel.OpenProcess(0x1000, False, pid)
                        if child:
                            self.workers[pid] = ctypes.c_void_p(child)
                            # A later open may refer to a reused PID. Keep the earlier bound on retries.
                            if first:
                                fresh[pid] = after
                found = self.kernel.Process32NextW(handle, ctypes.byref(row))
            self._confirm = fresh
        finally:
            self.kernel.CloseHandle(handle)

    def _lifetime(self, handle: ctypes.c_void_p) -> tuple[int, int]:
        start, end, kernel, user = (wintypes.FILETIME() for _ in range(4))
        if not self.kernel.GetProcessTimes(
            handle, ctypes.byref(start), ctypes.byref(end), ctypes.byref(kernel), ctypes.byref(user)
        ):
            raise OSError("Could not read the Unity process lifetime.")
        return (start.dwHighDateTime << 32) | start.dwLowDateTime, (
            end.dwHighDateTime << 32
        ) | end.dwLowDateTime

    def results(self) -> list[int]:
        missing = self.born_by.keys() - self.workers.keys()
        if missing:
            raise OSError(f"Could not observe Unity worker exits for {sorted(missing)}.")
        started, exited = self._lifetime(self.editor)
        codes: list[int] = []
        for pid, worker in self.workers.items():
            code = wintypes.DWORD()
            read = self.kernel.GetExitCodeProcess(worker, ctypes.byref(code))
            born, ended = self._lifetime(worker)
            if self.born_by[pid] < born:
                raise OSError(f"Could not confirm Unity worker PID {pid} at the first snapshot.")
            if born < started:
                continue  # An earlier process had the editor's PID.
            if not read:
                raise OSError("Could not read a Unity import worker exit code.")
            if not ended or exited <= ended:
                raise OSError(
                    f"Could not confirm worker exit before editor exit (status {code.value})."
                )
            codes.append(code.value)
        return codes

    def close(self) -> None:
        if self.editor:
            self.kernel.CloseHandle(self.editor)
            self.editor = ctypes.c_void_p()
        for handle in self.workers.values():
            self.kernel.CloseHandle(handle)
        self.workers.clear()
