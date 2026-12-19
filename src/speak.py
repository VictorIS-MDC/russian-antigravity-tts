import asyncio
import base64
import ctypes
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
import wave
from pathlib import Path
from queue import Queue

# Force IPv4 to prevent 21-second Windows TCP SYN timeouts on broken ISP IPv6 routes
_ORIG_GETADDRINFO = socket.getaddrinfo


def _ipv4_getaddrinfo(host, port, family=0, type=0, proto=0, flags=0):
    if family in (0, socket.AF_UNSPEC):
        try:
            res = _ORIG_GETADDRINFO(host, port, socket.AF_INET, type, proto, flags)
            if res:
                return res
        except Exception:
            pass
    return _ORIG_GETADDRINFO(host, port, family, type, proto, flags)


socket.getaddrinfo = _ipv4_getaddrinfo

TTS_DIR = Path.home() / ".gemini" / "config" / "tts"
MODELS_DIR = TTS_DIR / "models"
CONFIG_PATH = TTS_DIR / "config.json"
PID_PATH = TTS_DIR / "speaker.pid"
PAUSE_FLAG = TTS_DIR / "paused.flag"
LAST_TEXT_PATH = TTS_DIR / "last_text.txt"
PROGRESS_PATH = TTS_DIR / "progress.json"
CACHE_WAV_PATH = TTS_DIR / "last_audio.wav"
CACHE_MP3_PATH = TTS_DIR / "last_audio.mp3"
CACHE_META_PATH = TTS_DIR / "last_audio_meta.json"
GEMINI_KEY_PATH = TTS_DIR / "gemini_key.txt"
OPENROUTER_KEY_PATH = TTS_DIR / "openrouter_key.txt"
LOG_PATH = TTS_DIR / "tts.log"

PROCESS_TERMINATE = 0x0001
CREATE_NO_WINDOW = 0x08000000

OPENROUTER_MODELS = [
    "fish-audio/s3-pro:free",
    "fish-audio/s2.1-pro-free:free",
]

_SILERO_MODEL = None
_GEMINI_CLIENT = None
_GEMINI_KEY_LOADED = None

_EMOJI_AND_BOX_RE = re.compile(
    r"[\U00010000-\U0010FFFF"
    r"\u2500-\u259F"
    r"\u2600-\u27BF"
    r"\u2300-\u23FF"
    r"\uFE0E\uFE0F\u200D]+"
)


# ---------------- LOGGING & PROCESS CONTROL ----------------

def log(msg: str) -> None:
    try:
        TTS_DIR.mkdir(parents=True, exist_ok=True)
        ts = time.strftime("%Y-%m-%d %H:%M:%S")
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(f"[{ts}] [speak] {msg}\n")
        if LOG_PATH.stat().st_size > 65536:
            lines = LOG_PATH.read_text(encoding="utf-8", errors="ignore").splitlines()[-150:]
            LOG_PATH.write_text("\n".join(lines) + "\n", encoding="utf-8")
    except Exception:
        pass


def kill_pid(pid: int) -> None:
    if pid <= 0 or pid == os.getpid():
        return
    try:
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(PROCESS_TERMINATE, False, pid)
        if handle:
            kernel32.TerminateProcess(handle, 1)
            kernel32.CloseHandle(handle)
    except Exception:
        pass


def stop_previous_speaker() -> None:
    TTS_DIR.mkdir(parents=True, exist_ok=True)
    try:
        PAUSE_FLAG.unlink(missing_ok=True)
    except Exception:
        pass
    if PID_PATH.exists():
        try:
            old_pid = int(PID_PATH.read_text(encoding="utf-8").strip())
            kill_pid(old_pid)
        except Exception:
            pass
    try:
        PID_PATH.write_text(str(os.getpid()), encoding="utf-8")
    except Exception:
        pass


def load_config() -> dict:
    defaults = {
        "enabled": True,
        "engine": "gtts",
        "voice": "ru-RU-DmitryNeural",
        "rate": "+0%",
        "volume": "+0%",
        "silero_model": str(MODELS_DIR / "silero" / "v4_ru.pt"),
        "silero_voice": "aidar",
        "gemini_voice": "Puck",
        "openrouter_model": "fish-audio/s3-pro:free",
        "openrouter_voice": "2a1036d645634680b3cc69aeeb60375b",
        "piper_exe": str(MODELS_DIR / "piper" / "piper" / "piper.exe"),
        "piper_model": str(MODELS_DIR / "piper" / "ru_RU-ruslan-medium.onnx"),
        "piper_length_scale": 1.0,
        "max_chars": 6000,
    }
    try:
        if CONFIG_PATH.exists():
            data = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
            defaults.update(data)
    except Exception as e:
        log(f"config load error: {e}")
    return defaults


def resolve_silero_path(cfg: dict) -> str:
    p = str(cfg.get("silero_model", "")).strip()
    if p and os.path.exists(p):
        return p
    fallback = MODELS_DIR / "silero" / "v4_ru.pt"
    return str(fallback)


def resolve_piper_paths(cfg: dict) -> tuple[str, str]:
    exe = str(cfg.get("piper_exe", "")).strip()
    if not exe or not os.path.exists(exe):
        for cand in [
            MODELS_DIR / "piper" / "piper" / "piper.exe",
            MODELS_DIR / "piper" / "piper.exe",
        ]:
            if cand.exists():
                exe = str(cand)
                break
    mdl = str(cfg.get("piper_model", "")).strip()
    if not mdl or not os.path.exists(mdl):
        base = os.path.basename(mdl) if mdl else "ru_RU-ruslan-medium.onnx"
        cand_m = MODELS_DIR / "piper" / base
        if cand_m.exists():
            mdl = str(cand_m)
    return exe, mdl


# ---------------- SENTENCES, CHUNKS & PROGRESS ----------------

def raw_text_hash(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:16]


def cache_hash(text: str, cfg: dict) -> str:
    eng = str(cfg.get("engine", "gtts")).lower()
    key = "|".join([
        eng,
        str(cfg.get("voice", "")),
        str(cfg.get("rate", "")),
        str(cfg.get("silero_voice", "")),
        str(cfg.get("gemini_voice", "")),
        str(cfg.get("openrouter_model", "")),
        str(cfg.get("openrouter_voice", "")),
        os.path.basename(str(cfg.get("piper_model", ""))),
        str(cfg.get("piper_length_scale", "")),
        text,
    ])
    return hashlib.sha256(key.encode("utf-8")).hexdigest()[:16]


def split_sentences(text: str) -> list[str]:
    text = re.sub(r"\s+", " ", text).strip()
    if not text:
        return []
    parts = re.split(r"(?<!\d)(?<=[.!?…])\s+", text)
    return [p.strip() for p in parts if p.strip()]


def build_chunks_with_spans(
    sentences: list[str],
    start_sent: int,
    first_limit: int,
    next_limit: int,
) -> list[tuple[str, int, int, list[int]]]:
    subset = sentences[start_sent:]
    if not subset:
        return []

    chunks: list[tuple[str, int, int, list[int]]] = []
    buf_sents: list[str] = []
    buf_start = start_sent
    buf_len = 0
    limit = first_limit

    def flush() -> None:
        nonlocal buf_sents, buf_len, limit
        if not buf_sents:
            return
        txt = " ".join(buf_sents)
        lens = [len(s) for s in buf_sents]
        chunks.append((txt, buf_start, buf_start + len(buf_sents), lens))
        buf_sents = []
        buf_len = 0
        limit = next_limit

    for offset, sent in enumerate(subset):
        g_idx = start_sent + offset
        if len(sent) > next_limit + 80:
            flush()
            parts = re.split(r"(?<=[,;:])\s+", sent)
            sub = ""
            for p in parts:
                if sub and len(sub) + 1 + len(p) > limit:
                    chunks.append((sub, g_idx, g_idx + 1, [len(sub)]))
                    sub = p
                    limit = next_limit
                else:
                    sub = f"{sub} {p}".strip()
            if sub:
                chunks.append((sub, g_idx, g_idx + 1, [len(sub)]))
                limit = next_limit
            buf_start = g_idx + 1
            continue

        if buf_sents and buf_len + 1 + len(sent) > limit:
            flush()
            buf_start = g_idx

        if not buf_sents:
            buf_start = g_idx
        buf_sents.append(sent)
        buf_len += (1 if buf_len else 0) + len(sent)

    flush()
    return chunks


def load_progress(r_hash: str) -> dict | None:
    try:
        if PROGRESS_PATH.exists():
            data = json.loads(PROGRESS_PATH.read_text(encoding="utf-8"))
            if data.get("raw_hash") == r_hash:
                return data
    except Exception:
        pass
    return None


def save_progress(r_hash: str, sent_idx: int, total_sents: int, completed: bool = False) -> None:
    try:
        payload = {
            "raw_hash": r_hash,
            "sentence_idx": max(0, min(sent_idx, max(0, total_sents - 1))),
            "total_sentences": total_sents,
            "completed": completed,
            "updated": time.time(),
        }
        tmp = PROGRESS_PATH.with_suffix(".tmp")
        tmp.write_text(json.dumps(payload), encoding="utf-8")
        os.replace(tmp, PROGRESS_PATH)
    except Exception:
        pass


def estimate_sent_idx(sent_start: int, sent_lens: list[int], ratio: float) -> int:
    if not sent_lens or len(sent_lens) == 1:
        return sent_start
    total = sum(sent_lens)
    if total <= 0:
        return sent_start
    target = max(0.0, min(1.0, ratio)) * total
    acc = 0
    for i, ln in enumerate(sent_lens):
        acc += ln
        if target <= acc:
            return sent_start + i
    return sent_start + len(sent_lens) - 1


# ---------------- CACHE ----------------

def clear_cache_meta() -> None:
    try:
        CACHE_META_PATH.unlink(missing_ok=True)
    except Exception:
        pass


def get_cached_audio(h: str) -> str | None:
    try:
        if CACHE_META_PATH.exists():
            meta = json.loads(CACHE_META_PATH.read_text(encoding="utf-8"))
            if meta.get("hash") == h:
                p = meta.get("path", "")
                if p and os.path.exists(p) and os.path.getsize(p) > 44:
                    return p
    except Exception:
        pass
    return None


def save_cached_meta(h: str, path: str) -> None:
    try:
        CACHE_META_PATH.write_text(json.dumps({"hash": h, "path": path}), encoding="utf-8")
    except Exception:
        pass


def merge_wavs(wav_paths: list[str], out_wav: str) -> bool:
    valid = [p for p in wav_paths if os.path.exists(p) and os.path.getsize(p) > 44]
    if not valid:
        return False
    if len(valid) == 1:
        shutil.copy2(valid[0], out_wav)
        return True
    try:
        with wave.open(valid[0], "rb") as w0:
            params = w0.getparams()
            base_fmt = (params.nchannels, params.sampwidth, params.framerate, params.comptype)
            frames = [w0.readframes(w0.getnframes())]
        for p in valid[1:]:
            with wave.open(p, "rb") as wi:
                pi = wi.getparams()
                if (pi.nchannels, pi.sampwidth, pi.framerate, pi.comptype) != base_fmt:
                    log("merge_wavs skipped: mismatched WAV params across chunks")
                    return False
                frames.append(wi.readframes(wi.getnframes()))
        with wave.open(out_wav, "wb") as wo:
            wo.setparams(params)
            for fr in frames:
                wo.writeframes(fr)
        return True
    except Exception as e:
        log(f"merge_wavs error: {e}")
        return False


def merge_mp3s(mp3_paths: list[str], out_mp3: str) -> bool:
    valid = [p for p in mp3_paths if os.path.exists(p) and os.path.getsize(p) > 64]
    if not valid:
        return False
    if len(valid) == 1:
        shutil.copy2(valid[0], out_mp3)
        return True
    try:
        with open(out_mp3, "wb") as out:
            for p in valid:
                with open(p, "rb") as inp:
                    shutil.copyfileobj(inp, out)
        return os.path.getsize(out_mp3) > 64
    except Exception as e:
        log(f"merge_mp3s error: {e}")
        return False


# ---------------- TEXT NORMALIZER (COMMON + LOCAL PHONETICS) ----------------

_WORD_DICT = {
    "antigravity": "антигравити",
    "openrouter": "опен роутер",
    "openai": "опен эй ай",
    "chatgpt": "чат джи пи ти",
    "gpt": "джи пи ти",
    "gemini": "джемини",
    "claude": "клод",
    "deepseek": "дип сик",
    "qwen": "квен",
    "mistral": "мистраль",
    "grok": "грок",
    "llama": "лама",
    "neon": "неон",
    "argon": "аргон",
    "carbon": "карбон",
    "hydrogen": "гидроген",
    "orchestrator": "оркестратор",
    "llm": "эл эл эм",
    "mcp": "эм си пи",
    "tts": "ти ти эс",
    "gtts": "джи ти ти эс",
    "silero": "силеро",
    "piper": "пайпер",
    "edge": "эдж",
    "heygen": "хейджен",
    "elevenlabs": "элевен лабс",
    "fish": "фиш",
    "audio": "аудио",
    "voice": "войс",
    "prompt": "промпт",
    "prompts": "промпты",
    "token": "токен",
    "tokens": "токенов",
    "skill": "скилл",
    "skills": "скиллы",
    "plugin": "плагин",
    "plugins": "плагины",
    "hook": "хук",
    "hooks": "хуки",
    "chat": "чат",
    "fastapi": "фаст апи",
    "pywebview": "пай веб вью",
    "baydeep": "бэй дип",
    "github": "гитхаб",
    "gitlab": "гитлаб",
    "git": "гит",
    "python": "пайтон",
    "venv": "ви энв",
    "pip": "пип",
    "pytorch": "пай торч",
    "torch": "торч",
    "onnx": "онн икс",
    "api": "апи",
    "cli": "си эл ай",
    "sdk": "эс дэ ка",
    "json": "джейсон",
    "jsonl": "джейсон эл",
    "yaml": "ямл",
    "markdown": "маркдаун",
    "html": "эйч ти эм эл",
    "css": "си эс эс",
    "http": "эйч ти ти пи",
    "https": "эйч ти ти пи эс",
    "websocket": "веб сокет",
    "endpoint": "эндпоинт",
    "localhost": "локалхост",
    "sql": "эс кью эл",
    "sqlite": "эс кью лайт",
    "postgres": "постгрес",
    "docker": "докер",
    "node": "нода",
    "npm": "эн пи эм",
    "react": "реакт",
    "async": "асинк",
    "asyncio": "асинк айо",
    "await": "эвейт",
    "subprocess": "сабпроцесс",
    "popen": "пи опен",
    "stdout": "эс тэ дэ аут",
    "stderr": "эс тэ дэ эррор",
    "stdin": "эс тэ дэ ин",
    "pid": "пи ай ди",
    "mci": "эм си ай",
    "cache": "кэш",
    "resume": "резюм",
    "replay": "реплей",
    "restart": "рестарт",
    "fallback": "фоллбек",
    "timeout": "таймаут",
    "proxy": "прокси",
    "vpn": "ви пи эн",
    "dns": "ди эн эс",
    "ssh": "эс эс эйч",
    "ssl": "эс эс эл",
    "utf": "ю ти эф",
    "regex": "регекс",
    "commit": "коммит",
    "branch": "ветка",
    "merge": "мёрдж",
    "push": "пуш",
    "pull": "пулл",
    "backup": "бэкап",
    "config": "конфиг",
    "chunk": "чанк",
    "chunks": "чанки",
    "queue": "очередь",
    "worker": "воркер",
    "winforms": "винформс",
    "dotnet": "дотнет",
    "powershell": "пауэршелл",
    "windows": "виндовс",
    "linux": "линукс",
    "ubuntu": "убунту",
    "android": "андроид",
    "chrome": "хром",
    "google": "гугл",
    "microsoft": "майкрософт",
    "drive": "драйв",
    "cloud": "клауд",
    "studio": "студио",
    "exe": "экзе",
    "dll": "ди эл эл",
    "wav": "вав",
    "mp3": "эм пэ три",
    "pcm": "пи си эм",
    "zip": "зип",
    "pdf": "пэ дэ эф",
    "log": "лог",
    "gui": "гуи",
    "ui": "ю ай",
    "play": "плей",
    "stop": "стоп",
    "auto": "авто",
    "pause": "пауза",
    "control": "контрол",
    "stm32": "эс тэ эм тридцать два",
    "ch32v307": "си эйч тридцать два ви триста семь",
    "esp32": "е эс пэ тридцать два",
    "esp": "е эс пэ",
    "rj12": "эр джей двенадцать",
    "rj45": "эр джей сорок пять",
    "i2c": "ай ту си",
    "spi": "эс пи ай",
    "uart": "юарт",
    "pwm": "шим",
    "gpio": "джи пи ай о",
    "adc": "а цэ пэ",
    "dac": "цэ а пэ",
    "can": "кан",
    "usb": "ю эс би",
    "cpu": "процессор",
    "gpu": "видеокарта",
    "ram": "память",
    "ssd": "эс эс ди",
    "nvme": "эн ви эм е",
    "ddr4": "дэ дэ эр четыре",
    "rebar": "ребар",
    "bios": "биос",
    "uefi": "ю е эф ай",
    "ryzen": "райзен",
    "radeon": "радеон",
    "sapphire": "сапфир",
    "pulse": "пульс",
    "asus": "асус",
    "vivobook": "вивобук",
    "amd": "а эм дэ",
    "intel": "интел",
    "nvidia": "энвидиа",
    "peugeot": "пежо",
    "citroen": "ситроен",
    "stellantis": "стеллантис",
    "aisin": "айсин",
    "ep6fdt": "е пэ шесть эф дэ тэ",
    "diagbox": "диагбокс",
    "servicebox": "сервисбокс",
    "fanahub": "фанахаб",
    "fanatec": "фанатек",
    "csl": "си эс эл",
    "thrustmaster": "трастмастер",
    "th8a": "тэ аш восемь а",
    "tss": "тэ эс эс",
    "sparco": "спарко",
    "t3pa": "тэ три пэ а",
    "handbrake": "ручник",
}

_UNITS = ["ноль", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять"]
_TEENS = [
    "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать",
    "пятнадцать", "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать",
]
_TENS = ["", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто"]
_HUNDREDS = ["", "сто", "двести", "триста", "четыреста", "пятьсот", "шестьсот", "семьсот", "восемьсот", "девятьсот"]


def _plural_ru(n: int, form1: str, form2: str, form5: str) -> str:
    n = abs(n) % 100
    if 11 <= n <= 19:
        return form5
    u = n % 10
    if u == 1:
        return form1
    if 2 <= u <= 4:
        return form2
    return form5


def _num_under_1000(n: int, feminine: bool = False) -> str:
    if n == 0:
        return ""
    parts = []
    h = n // 100
    if h > 0:
        parts.append(_HUNDREDS[h])
    rem = n % 100
    if 10 <= rem <= 19:
        parts.append(_TEENS[rem - 10])
    else:
        t = rem // 10
        u = rem % 10
        if t > 0:
            parts.append(_TENS[t])
        if u > 0:
            if feminine and u == 1:
                parts.append("одна")
            elif feminine and u == 2:
                parts.append("две")
            else:
                parts.append(_UNITS[u])
    return " ".join(parts)


def num_to_ru(n: int) -> str:
    if n == 0:
        return "ноль"
    if n < 0:
        return "минус " + num_to_ru(-n)
    if n >= 1000000:
        return " ".join(_UNITS[int(d)] for d in str(n))
    parts = []
    th = n // 1000
    rem = n % 1000
    if th > 0:
        parts.append(_num_under_1000(th, feminine=True))
        parts.append(_plural_ru(th, "тысяча", "тысячи", "тысяч"))
    if rem > 0:
        parts.append(_num_under_1000(rem))
    return " ".join(p for p in parts if p)


def normalize_common(text: str) -> str:
    text = _EMOJI_AND_BOX_RE.sub(" ", text)

    def repl_currency(amount_str: str, f1: str, f2: str, f5: str) -> str:
        if "." in amount_str or "," in amount_str:
            return f"{amount_str} {f2}"
        try:
            n = int(amount_str)
            return f"{amount_str} {_plural_ru(n, f1, f2, f5)}"
        except Exception:
            return f"{amount_str} {f5}"

    text = re.sub(r"(\d+(?:[.,]\d+)?)\s*₪", lambda m: repl_currency(m.group(1), "шекель", "шекеля", "шекелей"), text)
    text = re.sub(r"₪\s*(\d+(?:[.,]\d+)?)", lambda m: repl_currency(m.group(1), "шекель", "шекеля", "шекелей"), text)
    text = re.sub(r"\$\s*(\d+(?:[.,]\d+)?)", lambda m: repl_currency(m.group(1), "доллар", "доллара", "долларов"), text)
    text = re.sub(r"(\d+(?:[.,]\d+)?)\s*\$", lambda m: repl_currency(m.group(1), "доллар", "доллара", "долларов"), text)
    text = re.sub(r"(\d+(?:[.,]\d+)?)\s*€", r"\1 евро", text)
    text = re.sub(r"€\s*(\d+(?:[.,]\d+)?)", r"\1 евро", text)
    text = re.sub(r"(\d+(?:[.,]\d+)?)\s*₽", lambda m: repl_currency(m.group(1), "рубль", "рубля", "рублей"), text)

    text = text.replace("₪", " шекелей ").replace("$", " долларов ").replace("€", " евро ").replace("₽", " рублей ")
    text = text.replace("->", ", ").replace("=>", ", ").replace("→", ", ").replace("!=", " не равно ")
    text = re.sub(r"\s+", " ", text).strip()
    return text


def _translit_latin_token(token: str) -> str:
    low = token.lower()
    if low in _WORD_DICT:
        return _WORD_DICT[low]

    spaced = re.sub(r"([a-z])([A-Z])", r"\1 \2", token)
    spaced = re.sub(r"([A-Z]+)([A-Z][a-z])", r"\1 \2", spaced)
    spaced = re.sub(r"([A-Za-z])(\d)", r"\1 \2", spaced)
    spaced = re.sub(r"(\d)([A-Za-z])", r"\1 \2", spaced)

    parts = spaced.split()
    out = []
    for p in parts:
        pl = p.lower()
        if pl in _WORD_DICT:
            out.append(_WORD_DICT[pl])
            continue
        if p.isdigit():
            out.append(p)
            continue
        w = pl
        for dig, ru in [
            ("tion", "шн"), ("sion", "жн"), ("shch", "щ"), ("sch", "щ"),
            ("ch", "ч"), ("sh", "ш"), ("zh", "ж"), ("th", "т"), ("ph", "ф"),
            ("kh", "х"), ("ts", "ц"), ("ck", "к"), ("qu", "кв"),
            ("ee", "и"), ("oo", "у"), ("ea", "и"), ("ai", "ай"), ("ay", "эй"),
            ("ey", "эй"), ("oy", "ой"), ("ou", "ау"),
        ]:
            w = w.replace(dig, ru)
        table = str.maketrans({
            "a": "а", "b": "б", "c": "к", "d": "д", "e": "е", "f": "ф",
            "g": "г", "h": "х", "i": "и", "j": "дж", "k": "к", "l": "л",
            "m": "м", "n": "н", "o": "о", "p": "п", "q": "к", "r": "р",
            "s": "с", "t": "т", "u": "у", "v": "в", "w": "в", "x": "кс",
            "y": "и", "z": "з",
        })
        out.append(w.translate(table))
    return " ".join(out)


def normalize_for_local(text: str, numbers_to_words: bool = True) -> str:
    text = normalize_common(text)

    text = re.sub(r"\b(\d+)\.(\d+)\.(\d+)\b", r"\1 точка \2 точка \3", text)
    text = re.sub(r"\b(\d+)[.,](\d+)\b", r"\1 и \2", text)

    text = re.sub(r"\b[A-Za-z][A-Za-z0-9_]*\b", lambda m: _translit_latin_token(m.group(0).replace("_", " ")), text)
    text = text.replace("_", " ").replace("/", " ").replace("\\", " ")
    text = text.replace("%", " процентов ").replace("+", " плюс ")

    if numbers_to_words:
        def repl_num(m: re.Match) -> str:
            try:
                return " " + num_to_ru(int(m.group(0))) + " "
            except Exception:
                return " "

        text = re.sub(r"\d+", repl_num, text)
        text = re.sub(r"[^А-Яа-яЁё.,!?\-:; ]+", " ", text)
    else:
        text = re.sub(r"[^А-Яа-яЁё0-9.,!?\-:; ]+", " ", text)

    text = re.sub(r"\s+([,.!?;:])", r"\1", text)
    text = re.sub(r"\s+", " ", text).strip()
    return text


# ---------------- MCI PLAYER WITH LIVE POSITION TRACKING ----------------

def mci_send(cmd: str) -> tuple[int, str]:
    winmm = ctypes.windll.winmm
    buf = ctypes.create_unicode_buffer(256)
    err = winmm.mciSendStringW(cmd, buf, 255, 0)
    return int(err), buf.value.strip().lower()


def play_audio_mci(
    path: str,
    alias: str,
    r_hash: str,
    sent_start: int,
    sent_lens: list[int],
    total_sents: int,
) -> bool:
    escaped = path.replace('"', "")
    mci_type = "waveaudio" if escaped.lower().endswith(".wav") else "mpegvideo"
    err, _ = mci_send(f'open "{escaped}" type {mci_type} alias {alias}')
    if err != 0:
        err, _ = mci_send(f'open "{escaped}" alias {alias}')
        if err != 0:
            log(f"MCI open error {err} for {path}")
            return False

    try:
        mci_send(f"set {alias} time format milliseconds")
        _, len_str = mci_send(f"status {alias} length")
        total_ms = int(len_str) if len_str.isdigit() else 0

        err, _ = mci_send(f"play {alias}")
        if err != 0:
            log(f"MCI play error {err} for {path}")
            return False

        save_progress(r_hash, sent_start, total_sents, completed=False)
        last_sent_saved = sent_start
        last_tick = time.time()
        is_paused = False

        while True:
            want_pause = PAUSE_FLAG.exists()
            if want_pause and not is_paused:
                mci_send(f"pause {alias}")
                is_paused = True
            elif not want_pause and is_paused:
                mci_send(f"resume {alias}")
                is_paused = False

            if not is_paused:
                err, mode = mci_send(f"status {alias} mode")
                if err != 0 or mode in ("stopped", ""):
                    break

                now = time.time()
                if total_ms > 0 and now - last_tick >= 0.35:
                    last_tick = now
                    _, pos_str = mci_send(f"status {alias} position")
                    if pos_str.isdigit():
                        ratio = int(pos_str) / total_ms
                        cur_s = estimate_sent_idx(sent_start, sent_lens, ratio)
                        if cur_s != last_sent_saved:
                            save_progress(r_hash, cur_s, total_sents, completed=False)
                            last_sent_saved = cur_s

            time.sleep(0.05)

        end_idx = sent_start + max(0, len(sent_lens) - 1)
        save_progress(r_hash, end_idx, total_sents, completed=(end_idx >= total_sents - 1))
        return True
    finally:
        mci_send(f"close {alias}")


# ---------------- SYNTHESIS BACKENDS ----------------

def _get_gemini_client():
    global _GEMINI_CLIENT, _GEMINI_KEY_LOADED
    if not GEMINI_KEY_PATH.exists():
        return None
    api_key = GEMINI_KEY_PATH.read_text(encoding="utf-8").strip()
    if not api_key:
        return None
    if _GEMINI_CLIENT is not None and _GEMINI_KEY_LOADED == api_key:
        return _GEMINI_CLIENT
    from google import genai
    _GEMINI_CLIENT = genai.Client(
        api_key=api_key,
        http_options={"api_version": "v1beta", "timeout": 35000},
    )
    _GEMINI_KEY_LOADED = api_key
    return _GEMINI_CLIENT


def synth_gemini_chunk(text: str, cfg: dict, out_base: str) -> tuple[str | None, bool]:
    client = _get_gemini_client()
    if client is None:
        log("Gemini API key missing")
        return None, True
    out_wav = out_base + ".wav"
    voice = cfg.get("gemini_voice", "Puck")
    clean = normalize_common(text)
    try:
        t0 = time.time()
        inter = client.interactions.create(
            model="gemini-3.8-flash-lite-tts",
            input=[{
                "type": "user_input",
                "content": [{"type": "text", "text": clean}],
            }],
            response_format={"type": "audio"},
            generation_config={"speech_config": [{"voice": voice}]},
        )
        if inter.output_audio and inter.output_audio.data:
            data = base64.b64decode(inter.output_audio.data)
            if len(data) > 44:
                with open(out_wav, "wb") as f:
                    f.write(data)
                log(f"Gemini ({voice}) {len(data)}B in {time.time() - t0:.2f}s")
                return out_wav, False
    except Exception as e:
        msg = f"{type(e).__name__}: {e}"
        log(f"Gemini error: {msg}")
        fatal = any(tok in msg for tok in ("429", "RESOURCE_EXHAUSTED", "403", "401", "API_KEY"))
        return None, fatal
    return None, False


def _openrouter_key() -> str:
    try:
        if OPENROUTER_KEY_PATH.exists():
            return OPENROUTER_KEY_PATH.read_text(encoding="utf-8").strip()
    except Exception:
        pass
    return ""


def synth_openrouter_chunk(text: str, cfg: dict, out_base: str, is_first: bool = False) -> tuple[str | None, bool]:
    key = _openrouter_key()
    if not key:
        log("OpenRouter API key missing")
        return None, True

    out_mp3 = out_base + ".mp3"
    clean = normalize_common(text)
    primary = cfg.get("openrouter_model", OPENROUTER_MODELS[0])
    voice_id = str(cfg.get("openrouter_voice", "2a1036d645634680b3cc69aeeb60375b")).strip() or "alloy"
    candidates = [primary] + [m for m in OPENROUTER_MODELS if m != primary]
    timeout_sec = 14 if is_first else 30
    fatal_all = True

    for model in candidates:
        for v_try in ([voice_id, "alloy"] if voice_id != "alloy" else ["alloy"]):
            body = json.dumps({
                "model": model,
                "input": clean,
                "voice": v_try,
                "response_format": "mp3",
            }).encode("utf-8")
            req = urllib.request.Request(
                "https://openrouter.ai/api/v1/audio/speech",
                data=body,
                headers={
                    "Authorization": f"Bearer {key}",
                    "Content-Type": "application/json",
                    "HTTP-Referer": "https://github.com/Antigravity-TTS",
                    "X-Title": "Antigravity TTS",
                },
                method="POST",
            )
            try:
                t0 = time.time()
                with urllib.request.urlopen(req, timeout=timeout_sec) as resp:
                    data = resp.read()
                if len(data) > 128:
                    with open(out_mp3, "wb") as f:
                        f.write(data)
                    log(f"OpenRouter ({model}, v={v_try[:8]}) {len(data)}B in {time.time() - t0:.2f}s")
                    return out_mp3, False
            except urllib.error.HTTPError as e:
                err_txt = ""
                try:
                    err_txt = e.read().decode("utf-8", errors="ignore")[:200]
                except Exception:
                    pass
                log(f"OpenRouter ({model}, v={v_try[:8]}) HTTP {e.code}: {err_txt}")
                if e.code == 400 and "Reference not found" in err_txt and v_try != "alloy":
                    continue
                if e.code not in (401, 402, 403, 429):
                    fatal_all = False
                break
            except Exception as e:
                log(f"OpenRouter ({model}, v={v_try[:8]}) error: {type(e).__name__}: {e}")
                fatal_all = False
                break

    return None, fatal_all


async def _edge_save_async(text: str, voice: str, rate: str, volume: str, out_mp3: str, timeout_sec: float) -> bool:
    import edge_tts
    communicate = edge_tts.Communicate(text=text, voice=voice, rate=rate, volume=volume)
    await asyncio.wait_for(communicate.save(out_mp3), timeout=timeout_sec)
    return os.path.exists(out_mp3) and os.path.getsize(out_mp3) > 128


def synth_edge_chunk(text: str, cfg: dict, out_base: str, is_first: bool = False) -> tuple[str | None, bool]:
    out_mp3 = out_base + ".mp3"
    voice = cfg.get("voice", "ru-RU-DmitryNeural")
    rate = cfg.get("rate", "+0%")
    volume = cfg.get("volume", "+0%")
    clean = normalize_common(text)
    timeout_sec = 8.0 if is_first else 15.0

    for attempt in range(1, 3):
        try:
            t0 = time.time()
            ok = asyncio.run(_edge_save_async(clean, voice, rate, volume, out_mp3, timeout_sec))
            if ok:
                log(f"Edge ({voice}) {os.path.getsize(out_mp3)}B in {time.time() - t0:.2f}s")
                return out_mp3, False
        except Exception as e:
            err_name = type(e).__name__
            log(f"Edge attempt {attempt} failed: {err_name}: {e}")
            # If Bing Speech explicitly closes socket (1006 IP block), fail fast to fallback without wasting 15s
            if "ConnectionClosedBeforeAudio" in err_name or "1006" in str(e):
                return None, True
            if attempt < 2:
                time.sleep(0.3)
    # Mark Edge unavailable for remaining chunks of this utterance to prevent repeated multi-chunk stalls
    return None, True


def _split_plain_subchunks(text: str, max_len: int) -> list[str]:
    if len(text) <= max_len:
        return [text]
    sents = split_sentences(text)
    out: list[str] = []
    buf = ""
    for s in sents:
        if len(s) > max_len:
            if buf:
                out.append(buf)
                buf = ""
            words = s.split()
            wbuf = ""
            for w in words:
                if wbuf and len(wbuf) + 1 + len(w) > max_len:
                    out.append(wbuf)
                    wbuf = w
                else:
                    wbuf = f"{wbuf} {w}".strip()
            if wbuf:
                out.append(wbuf)
            continue
        if buf and len(buf) + 1 + len(s) > max_len:
            out.append(buf)
            buf = s
        else:
            buf = f"{buf} {s}".strip()
    if buf:
        out.append(buf)
    return out


def synth_gtts_chunk(text: str, cfg: dict, out_base: str, is_first: bool = False) -> tuple[str | None, bool]:
    out_mp3 = out_base + ".mp3"
    clean = normalize_common(text)
    subchunks = _split_plain_subchunks(clean, 850)
    try:
        from gtts import gTTS
        t0 = time.time()
        parts: list[str] = []
        for idx, sub in enumerate(subchunks):
            if not is_first or idx > 0:
                time.sleep(0.25)
            sub_path = out_mp3 if len(subchunks) == 1 else f"{out_base}_g{idx:02d}.mp3"
            tts = gTTS(text=sub, lang="ru", slow=False)
            tts.save(sub_path)
            if os.path.exists(sub_path) and os.path.getsize(sub_path) > 128:
                parts.append(sub_path)
            else:
                return None, False
        if len(parts) > 1 and not merge_mp3s(parts, out_mp3):
            return None, False
        if os.path.exists(out_mp3) and os.path.getsize(out_mp3) > 128:
            log(f"gTTS {os.path.getsize(out_mp3)}B in {time.time() - t0:.2f}s")
            return out_mp3, False
    except Exception as e:
        log(f"gTTS error: {type(e).__name__}: {e}")
    return None, False


def _get_silero_model(model_path: str):
    global _SILERO_MODEL
    if _SILERO_MODEL is not None:
        return _SILERO_MODEL
    import torch
    torch.set_num_threads(4)
    imp = torch.package.PackageImporter(model_path)
    _SILERO_MODEL = imp.load_pickle("tts_models", "model")
    _SILERO_MODEL.to(torch.device("cpu"))
    return _SILERO_MODEL


def synth_silero_chunk(text: str, cfg: dict, out_base: str) -> tuple[str | None, bool]:
    model_path = resolve_silero_path(cfg)
    speaker = cfg.get("silero_voice", "aidar")
    if not os.path.exists(model_path):
        log(f"Silero model not installed: {model_path}")
        return None, True

    clean_ru = normalize_for_local(text, numbers_to_words=True)
    if not clean_ru or not re.search(r"[А-Яа-яЁё]", clean_ru):
        return None, False

    out_wav = out_base + ".wav"
    subchunks = _split_plain_subchunks(clean_ru, 500)
    try:
        t0 = time.time()
        model = _get_silero_model(model_path)
        parts: list[str] = []
        for idx, sub in enumerate(subchunks):
            if not re.search(r"[А-Яа-яЁё]", sub):
                continue
            sub_path = out_wav if len(subchunks) == 1 else f"{out_base}_s{idx:02d}.wav"
            model.save_wav(
                text=sub,
                speaker=speaker,
                sample_rate=48000,
                put_accent=True,
                put_yo=True,
                audio_path=sub_path,
            )
            if os.path.exists(sub_path) and os.path.getsize(sub_path) > 44:
                parts.append(sub_path)
        if not parts:
            return None, False
        if len(parts) > 1 and not merge_wavs(parts, out_wav):
            return None, False
        if os.path.exists(out_wav) and os.path.getsize(out_wav) > 44:
            log(f"Silero48k ({speaker}) {os.path.getsize(out_wav)}B in {time.time() - t0:.2f}s")
            return out_wav, False
    except Exception as e:
        log(f"Silero error: {type(e).__name__}: {e}")
        if "No module named 'torch'" in str(e):
            return None, True
    return None, False


def synth_piper_chunk(text: str, cfg: dict, out_base: str) -> tuple[str | None, bool]:
    piper_exe, piper_model = resolve_piper_paths(cfg)
    length_scale = str(cfg.get("piper_length_scale", 1.0))

    if not piper_exe or not os.path.exists(piper_exe) or not piper_model or not os.path.exists(piper_model):
        log(f"Piper binary/model not installed ({piper_exe}, {piper_model})")
        return None, True

    clean_ru = normalize_for_local(text, numbers_to_words=False)
    if not clean_ru:
        return None, False

    out_wav = out_base + ".wav"
    si = subprocess.STARTUPINFO()
    si.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    si.wShowWindow = 0

    proc = None
    try:
        t0 = time.time()
        proc = subprocess.Popen(
            [
                piper_exe,
                "--model", piper_model,
                "--length_scale", length_scale,
                "--noise_scale", "0.55",
                "--noise_w", "0.65",
                "--sentence_silence", "0.22",
                "--output_file", out_wav,
            ],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            startupinfo=si,
            creationflags=CREATE_NO_WINDOW,
        )
        try:
            _, stderr = proc.communicate(input=clean_ru.encode("utf-8"), timeout=30)
        except subprocess.TimeoutExpired:
            proc.kill()
            _, stderr = proc.communicate()
            log(f"Piper timeout; stderr={stderr.decode('utf-8', errors='ignore')[:200]}")
            return None, False

        if proc.returncode == 0 and os.path.exists(out_wav) and os.path.getsize(out_wav) > 44:
            log(f"Piper (ls={length_scale}) {os.path.getsize(out_wav)}B in {time.time() - t0:.2f}s")
            return out_wav, False
        log(f"Piper error rc={proc.returncode}: {stderr.decode('utf-8', errors='ignore')[:200]}")
    except Exception as e:
        log(f"Piper exception: {type(e).__name__}: {e}")
        if proc is not None and proc.poll() is None:
            try:
                proc.kill()
                proc.communicate()
            except Exception:
                pass
    return None, False


def synth_by_engine(engine: str, text: str, cfg: dict, out_base: str, is_first: bool = False) -> tuple[str | None, bool]:
    if engine == "gemini":
        return synth_gemini_chunk(text, cfg, out_base)
    if engine == "openrouter":
        return synth_openrouter_chunk(text, cfg, out_base, is_first=is_first)
    if engine == "edge":
        return synth_edge_chunk(text, cfg, out_base, is_first=is_first)
    if engine == "gtts":
        return synth_gtts_chunk(text, cfg, out_base, is_first=is_first)
    if engine == "silero":
        return synth_silero_chunk(text, cfg, out_base)
    return synth_piper_chunk(text, cfg, out_base)


def chunk_limits_for(engine: str) -> tuple[int, int]:
    return {
        "gemini": (200, 2600),
        "openrouter": (220, 2400),
        "edge": (200, 1400),
        "gtts": (180, 900),
        "silero": (180, 450),
        "piper": (200, 800),
    }.get(engine, (200, 800))


def fallback_chain_for(engine: str) -> list[str]:
    has_or = bool(_openrouter_key())
    if engine == "gemini":
        return (["openrouter"] if has_or else []) + ["silero", "piper", "gtts"]
    if engine == "openrouter":
        return ["silero", "piper", "gtts"]
    if engine == "edge":
        return (["openrouter"] if has_or else []) + ["gtts", "silero", "piper"]
    if engine == "gtts":
        return (["openrouter"] if has_or else []) + ["silero", "piper"]
    if engine == "silero":
        return ["piper", "gtts"]
    return ["silero", "gtts"]


# ---------------- UNIFIED STREAMING PIPELINE ----------------

def stream_and_play(
    sentences: list[str],
    start_sent: int,
    cfg: dict,
    r_hash: str,
    c_hash: str,
    allow_cache: bool,
) -> bool:
    engine = str(cfg.get("engine", "gtts")).lower()
    first_lim, next_lim = chunk_limits_for(engine)
    chunks = build_chunks_with_spans(sentences, start_sent, first_lim, next_lim)
    if not chunks:
        return False

    if allow_cache:
        clear_cache_meta()

    tmp_dir = tempfile.mkdtemp(prefix="agy_tts_")
    q: Queue = Queue(maxsize=4)
    total_sents = len(sentences)

    def consumer() -> None:
        while True:
            item = q.get()
            if item is None:
                break
            idx, path, s_start, s_lens = item
            try:
                play_audio_mci(path, f"agy_tts_{os.getpid()}_{idx}", r_hash, s_start, s_lens, total_sents)
            except Exception as e:
                log(f"player error on chunk {idx}: {e}")

    player_thread = threading.Thread(target=consumer, daemon=True)
    player_thread.start()

    primary_files: list[str] = []
    all_primary_ok = True
    primary_dead = False
    played_any = False
    fallbacks = fallback_chain_for(engine)

    try:
        for i, (chunk_text, s_start, _s_end, s_lens) in enumerate(chunks):
            out_base = os.path.join(tmp_dir, f"c_{i:03d}")
            audio_path: str | None = None

            if not primary_dead:
                audio_path, is_fatal = synth_by_engine(engine, chunk_text, cfg, out_base, is_first=(i == 0))
                if audio_path is not None:
                    primary_files.append(audio_path)
                else:
                    all_primary_ok = False
                    if is_fatal:
                        primary_dead = True
                        log(f"Primary engine '{engine}' unavailable -> switching remainder to fallback")

            if audio_path is None:
                all_primary_ok = False
                for fb in fallbacks:
                    fb_path, _ = synth_by_engine(fb, chunk_text, cfg, f"{out_base}_{fb}", is_first=(i == 0))
                    if fb_path is not None:
                        audio_path = fb_path
                        log(f"Chunk {i} seamlessly recovered via '{fb}'")
                        break

            if audio_path is not None:
                played_any = True
                q.put((i, audio_path, s_start, s_lens))
            else:
                log(f"Chunk {i} failed on ALL engines")

        q.put(None)
        player_thread.join()

        if allow_cache and all_primary_ok and len(primary_files) == len(chunks):
            ext = os.path.splitext(primary_files[0])[1].lower()
            if ext == ".wav" and merge_wavs(primary_files, str(CACHE_WAV_PATH)):
                save_cached_meta(c_hash, str(CACHE_WAV_PATH))
                log(f"Cached full WAV ({os.path.getsize(CACHE_WAV_PATH)}B)")
            elif ext == ".mp3" and merge_mp3s(primary_files, str(CACHE_MP3_PATH)):
                save_cached_meta(c_hash, str(CACHE_MP3_PATH))
                log(f"Cached full MP3 ({os.path.getsize(CACHE_MP3_PATH)}B)")

        return played_any
    finally:
        try:
            shutil.rmtree(tmp_dir, ignore_errors=True)
        except Exception:
            pass


# ---------------- ENTRYPOINT ----------------

def main() -> None:
    stop_previous_speaker()

    arg = sys.argv[1] if len(sys.argv) > 1 else str(LAST_TEXT_PATH)
    is_replay = arg == "--replay"
    is_resume = arg == "--resume"
    text_file = LAST_TEXT_PATH if (is_replay or is_resume) else Path(arg)

    if not text_file.exists():
        log(f"text file missing: {text_file}")
        return

    try:
        text = text_file.read_text(encoding="utf-8").strip()
    except Exception as e:
        log(f"read text error: {e}")
        return
    finally:
        if not (is_replay or is_resume) and os.path.abspath(str(text_file)) != os.path.abspath(str(LAST_TEXT_PATH)):
            try:
                LAST_TEXT_PATH.write_text(text, encoding="utf-8")
                text_file.unlink(missing_ok=True)
            except Exception:
                pass

    if not text:
        return

    cfg = load_config()
    max_chars = int(cfg.get("max_chars", 6000))
    if len(text) > max_chars:
        text = text[:max_chars].rsplit(" ", 1)[0] + ". Остальной текст смотрите на экране."

    sentences = split_sentences(text)
    if not sentences:
        return

    r_hash = raw_text_hash(text)
    c_hash = cache_hash(text, cfg)

    start_sent = 0
    if is_resume:
        prog = load_progress(r_hash)
        if prog and prog.get("sentence_idx", 0) > 0:
            start_sent = max(0, int(prog["sentence_idx"]) - 1)
            log(f"Resuming from sentence {start_sent}/{len(sentences)} (saved={prog.get('sentence_idx')})")
    else:
        save_progress(r_hash, 0, len(sentences), completed=False)

    try:
        if start_sent == 0:
            cached = get_cached_audio(c_hash)
            if cached:
                log(f"Playing cached audio: {cached}")
                sent_lens = [len(s) for s in sentences]
                play_audio_mci(cached, f"agy_tts_cache_{os.getpid()}", r_hash, 0, sent_lens, len(sentences))
                return

        stream_and_play(
            sentences=sentences,
            start_sent=start_sent,
            cfg=cfg,
            r_hash=r_hash,
            c_hash=c_hash,
            allow_cache=(start_sent == 0),
        )
    finally:
        try:
            PAUSE_FLAG.unlink(missing_ok=True)
            if PID_PATH.exists() and PID_PATH.read_text(encoding="utf-8").strip() == str(os.getpid()):
                PID_PATH.unlink(missing_ok=True)
        except Exception:
            pass


if __name__ == "__main__":
    main()
