#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""One page of a browser that Playwright starts, for the WebGL checks.

The drive speaks to Chromium itself. Firefox and WebKit have no DevTools socket,
so they need the ``playwright`` package and its browser builds::

    uv run --no-project --with playwright==1.66.1 python -m playwright install firefox webkit

Firefox needs a display for WebGL, also in headless mode. ``xvfb-run`` gives one.
"""

from __future__ import annotations

import importlib
import time
from typing import TYPE_CHECKING, Protocol, cast

if TYPE_CHECKING:
    from collections.abc import Callable

ENGINES: tuple[str, ...] = ("chromium", "firefox", "webkit")
# Playwright lifts the rule that a page makes no sound before its first click. The shim holds WebKit's contexts instead.
FIREFOX_PREFERENCES: dict[str, object] = {
    "media.autoplay.default": 1,
    "media.autoplay.blocking_policy": 0,
    "media.autoplay.block-webaudio": True,
}


class DriveFailure(Exception):
    """A rejected WebGL drive run."""


class PageConnection(Protocol):
    """What the drive asks of a page, in each browser."""

    def navigate(self, url: str) -> None: ...
    def evaluate(self, expression: str, *, await_promise: bool = False) -> object: ...
    def evaluate_text(self, expression: str) -> str: ...
    def click(self, x: int, y: int) -> None: ...
    def close(self) -> None: ...


class BrowserState(Protocol):
    """Whether the browser still runs, as ``subprocess.Popen`` tells it."""

    @property
    def returncode(self) -> int | None: ...
    def poll(self) -> int | None: ...


class _Mouse(Protocol):
    def click(self, x: float, y: float) -> None: ...


class _ConsoleMessage(Protocol):
    @property
    def text(self) -> str: ...


class _Page(Protocol):
    @property
    def mouse(self) -> _Mouse: ...
    def goto(self, url: str) -> object: ...
    def evaluate(self, expression: str) -> object: ...
    def on(self, event: str, listener: Callable[[_ConsoleMessage], None]) -> None: ...
    def wait_for_timeout(self, milliseconds: float) -> None: ...
    def is_closed(self) -> bool: ...


class _Browser(Protocol):
    @property
    def version(self) -> str: ...
    def new_page(self) -> _Page: ...
    def is_connected(self) -> bool: ...
    def close(self) -> None: ...


class _BrowserType(Protocol):
    def launch(self, *, firefox_user_prefs: dict[str, object] | None) -> _Browser: ...


class _Driver(Protocol):
    def stop(self) -> None: ...


class EnginePage:
    """A page with the calls that the drive makes, so that one drive runs each browser."""

    def __init__(self, engine: str) -> None:
        if engine not in ENGINES:
            raise DriveFailure(f"unknown browser engine {engine!r}; use one of {ENGINES}.")
        try:
            api = importlib.import_module("playwright.sync_api")
        except ImportError as error:
            raise DriveFailure(
                f"{engine} needs the playwright package: uv run --no-project --with playwright ..."
            ) from error
        self.engine = engine
        self._errors = cast("type[Exception]", api.Error)
        self._driver = cast("_Driver", api.sync_playwright().start())
        try:
            browser_type = cast("_BrowserType", getattr(self._driver, engine))
            self._browser = browser_type.launch(
                firefox_user_prefs=FIREFOX_PREFERENCES if engine == "firefox" else None
            )
            self._page = self._browser.new_page()
            self._logs: list[str] = []
            self._page.on("console", lambda message: self._logs.append(message.text))
        except self._errors as error:
            self._driver.stop()
            raise DriveFailure(f"{engine} did not start: {error}") from error
        self.version = self._browser.version

    def navigate(self, url: str) -> None:
        try:
            self._page.goto(url)
        except self._errors as error:
            raise DriveFailure(f"{self.engine} could not open {url}: {error}") from error

    def wait_for_log(self, text: str, seconds: float) -> bool:
        """Wait for a console line, and ask the page nothing.

        Playwright counts each ``evaluate`` in Firefox as a click, and the page may then play sound.
        """
        deadline = time.monotonic() + seconds
        try:
            while not any(text in line for line in self._logs):
                if time.monotonic() >= deadline or self.poll() is not None:
                    return False
                self._page.wait_for_timeout(250.0)
        except self._errors:
            return False
        return True

    def evaluate(self, expression: str, *, await_promise: bool = False) -> object:
        # Playwright waits for each promise, so a caller that does not want that must not return one.
        del await_promise
        try:
            return self._page.evaluate(expression)
        except self._errors as error:
            raise DriveFailure(f"the page evaluation failed: {error}") from error

    def evaluate_text(self, expression: str) -> str:
        value = self.evaluate(expression)
        return value if isinstance(value, str) else ""

    def click(self, x: int, y: int) -> None:
        try:
            self._page.mouse.click(x, y)
        except self._errors as error:
            raise DriveFailure(f"the click failed: {error}") from error

    @property
    def returncode(self) -> int | None:
        return None if self._browser.is_connected() and not self._page.is_closed() else 1

    def poll(self) -> int | None:
        return self.returncode

    def close(self) -> None:
        try:
            self._browser.close()
        except self._errors:
            # A browser that crashed is closed already.
            pass
        finally:
            self._driver.stop()
