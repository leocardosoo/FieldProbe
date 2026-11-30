"""Idioma das mensagens dos simuladores (português ou inglês).

Escolha: variável de ambiente FIELDPROBE_LANG=pt ou FIELDPROBE_LANG=en; sem ela, segue o idioma do
Windows/sistema (português → pt, qualquer outro → en).
Uso nos simuladores: print(T("Conectado", "Connected")).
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
        import ctypes  # Windows: idioma da interface do usuário (0x16 = português)
        if ctypes.windll.kernel32.GetUserDefaultUILanguage() & 0x3FF == 0x16:
            return "pt"
        return "en"
    except (AttributeError, OSError):
        pass
    name = (locale.getlocale()[0] or os.environ.get("LANG", "")).lower()
    return "pt" if name.startswith(("pt", "portuguese")) else "en"


LANG = _detect()


def T(pt: str, en: str) -> str:
    """Texto no idioma atual."""
    return pt if LANG == "pt" else en
