"""Language of the simulators' messages (Portuguese or English).

Choice: environment variable FIELDPROBE_LANG=pt or FIELDPROBE_LANG=en; without it, follows the
Windows/system language (Portuguese → pt, anything else → en).
Usage in the simulators: print(T("Conectado", "Connected")).
"""
import locale
import os


def _detect() -> str:
    forced = os.environ.get("FIELDPROBE_LANG", "").strip().lower()
    if forced.startswith("pt"):
        return "pt"
    if forced.startswith("en"):
        return "en"
    try:
        import ctypes  # Windows: user interface language (0x16 = Portuguese)
        if ctypes.windll.kernel32.GetUserDefaultUILanguage() & 0x3FF == 0x16:
            return "pt"
        return "en"
    except (AttributeError, OSError):
        pass
    name = (locale.getlocale()[0] or os.environ.get("LANG", "")).lower()
    return "pt" if name.startswith(("pt", "portuguese")) else "en"


LANG = _detect()


def T(pt: str, en: str) -> str:
    """Text in the current language."""
    return pt if LANG == "pt" else en
