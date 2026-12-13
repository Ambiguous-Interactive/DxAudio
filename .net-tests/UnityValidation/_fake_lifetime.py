"""An OS lock identifies one fake Unity process even after its PID is reused."""

from __future__ import annotations

import errno
import sys
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from pathlib import Path
    from typing import BinaryIO

if sys.platform == "win32":
    import msvcrt
else:
    import fcntl


def _lock(stream: BinaryIO) -> None:
    if sys.platform == "win32":
        msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
    else:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)


def hold(path: Path) -> BinaryIO:
    """Keep the returned handle open for the process lifetime, including forced exits."""
    path.write_bytes(b"0")
    stream = path.open("r+b")
    try:
        _lock(stream)
    except OSError:
        stream.close()
        raise
    return stream


def is_alive(path: Path) -> bool:
    """Only contention means alive. A missing or inaccessible marker must fail the test."""
    with path.open("r+b") as stream:
        try:
            _lock(stream)
        except OSError as error:
            if error.errno in (errno.EACCES, errno.EAGAIN):
                return True
            raise
    return False
