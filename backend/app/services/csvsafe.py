"""Make uploaded CSV text safe for the csv module: a NUL byte or a lone carriage return makes it raise instead of read."""
from __future__ import annotations


def clean(text: str) -> str:
    return text.replace("\x00", "").replace("\r\n", "\n").replace("\r", "\n")
