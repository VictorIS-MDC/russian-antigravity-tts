import ctypes
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

TTS_DIR = Path.home() / ".gemini" / "config" / "tts"
CONFIG_PATH = TTS_DIR / "config.json"
PID_PATH = TTS_DIR / "speaker.pid"
PAUSE_FLAG = TTS_DIR / "paused.flag"
LAST_TEXT_PATH = TTS_DIR / "last_text.txt"
PROGRESS_PATH = TTS_DIR / "progress.json"
STATE_PATH = TTS_DIR / "last_spoken.json"
LOG_PATH = TTS_DIR / "tts.log"
VENV_PYTHON = TTS_DIR / "venv" / "Scripts" / "python.exe"
SPEAK_SCRIPT = TTS_DIR / "speak.py"

PROCESS_TERMINATE = 0x0001
CREATE_NO_WINDOW = 0x08000000

_EMOJI_AND_BOX_RE = re.compile(
    r"[\U00010000-\U0010FFFF"
    r"\u2500-\u259F"
    r"\u2600-\u27BF"
    r"\u2300-\u23FF"
    r"\uFE0E\uFE0F\u200D]+"
)


def log(msg: str) -> None:
    try:
        TTS_DIR.mkdir(parents=True, exist_ok=True)
        ts = time.strftime("%Y-%m-%d %H:%M:%S")
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(f"[{ts}] [hook] {msg}\n")
        if LOG_PATH.stat().st_size > 32768:
            lines = LOG_PATH.read_text(encoding="utf-8", errors="ignore").splitlines()[-100:]
            LOG_PATH.write_text("\n".join(lines) + "\n", encoding="utf-8")
    except Exception:
        pass


def stop_current_speaker() -> None:
    try:
        PAUSE_FLAG.unlink(missing_ok=True)
    except Exception:
        pass
    if not PID_PATH.exists():
        return
    try:
        pid = int(PID_PATH.read_text(encoding="utf-8").strip())
        if pid > 0 and pid != os.getpid():
            kernel32 = ctypes.windll.kernel32
            handle = kernel32.OpenProcess(PROCESS_TERMINATE, False, pid)
            if handle:
                kernel32.TerminateProcess(handle, 1)
                kernel32.CloseHandle(handle)
        PID_PATH.unlink(missing_ok=True)
    except Exception:
        pass


def load_config() -> dict:
    try:
        if CONFIG_PATH.exists():
            return json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
    except Exception:
        pass
    return {"enabled": True}


def get_last_model_response(transcript_path: str) -> tuple[int | None, str]:
    p = Path(os.path.expanduser(transcript_path))
    if not p.exists():
        return None, ""

    lines = p.read_text(encoding="utf-8", errors="replace").splitlines()
    target_step = None
    content = ""
    truncated = False

    for line in reversed(lines):
        line = line.strip()
        if not line:
            continue
        try:
            obj = json.loads(line)
        except Exception:
            continue
        if obj.get("source") == "MODEL" and obj.get("type") == "PLANNER_RESPONSE":
            c = obj.get("content", "")
            if isinstance(c, str) and c.strip():
                target_step = obj.get("step_index")
                content = c
                trunc = obj.get("truncated_fields") or []
                truncated = "content" in trunc
                break

    if truncated and target_step is not None:
        full_p = p.with_name("transcript_full.jsonl")
        if full_p.exists():
            try:
                for line in reversed(full_p.read_text(encoding="utf-8", errors="replace").splitlines()):
                    if not line.strip():
                        continue
                    obj = json.loads(line)
                    if obj.get("step_index") == target_step and obj.get("content"):
                        content = obj["content"]
                        break
            except Exception:
                pass

    return target_step, content


def clean_for_speech(text: str) -> str:
    had_code = bool(re.search(r"```[\s\S]*?```", text))
    text = re.sub(r"```[\s\S]*?```", " ", text)

    text = re.sub(r"<plugin-card[^>]*>.*?</plugin-card>", " ", text, flags=re.DOTALL)
    text = re.sub(r"</?[a-zA-Z][^>]*>", " ", text)

    text = re.sub(r"\[([^\]]+)\]\([^)]+\)", r"\1", text)
    text = re.sub(r"(?:https?|file)://\S+", " ", text)

    def shorten_win_path(m: re.Match) -> str:
        raw = m.group(0).strip("`'\"")
        base = os.path.basename(raw.rstrip("\\/"))
        return base if base else " "

    text = re.sub(r"[A-Za-z]:\\[^\s`'\"<>|]+", shorten_win_path, text)

    text = re.sub(r"^\s*\|?[\s:-]+\|[\s|:-]*$", " ", text, flags=re.MULTILINE)
    text = re.sub(r"^\s*\|", "", text, flags=re.MULTILINE)
    text = re.sub(r"\|\s*$", "", text, flags=re.MULTILINE)
    text = re.sub(r"\s*\|\s*", ", ", text)
    text = re.sub(r"^\s*[-*_]{3,}\s*$", " ", text, flags=re.MULTILINE)

    text = re.sub(r"^\s*>\s*", "", text, flags=re.MULTILINE)
    text = re.sub(r"^\s*#{1,6}\s*", "", text, flags=re.MULTILINE)
    text = re.sub(r"^\s*[-*•▪▫]\s+", "", text, flags=re.MULTILINE)

    text = text.replace("`", "")
    text = re.sub(r"\*\*([^*]+)\*\*", r"\1", text)
    text = re.sub(r"__([^_]+)__", r"\1", text)
    text = re.sub(r"(?<!\w)\*([^*]+)\*(?!\w)", r"\1", text)

    text = _EMOJI_AND_BOX_RE.sub(" ", text)
    text = text.replace("->", ", ").replace("=>", ", ").replace("→", ", ").replace("—", " - ")

    lines = [ln.strip(" ,;") for ln in text.splitlines() if ln.strip(" ,;")]
    joined = []
    for ln in lines:
        if ln[-1] not in ".!?…,:;":
            ln += "."
        joined.append(ln)
    text = " ".join(joined)

    text = re.sub(r"\s+([,.!?;:])", r"\1", text)
    text = re.sub(r"([,.])\s*[,.]+", r"\1", text)
    text = re.sub(r"\s+", " ", text).strip()

    if not text and had_code:
        text = "Код готов и показан на экране."
    return text


def already_spoken(conv_id: str, step_index: int | None) -> bool:
    if step_index is None:
        return False
    try:
        if STATE_PATH.exists():
            st = json.loads(STATE_PATH.read_text(encoding="utf-8"))
            if st.get("conversationId") == conv_id and st.get("step_index") == step_index:
                return True
    except Exception:
        pass
    return False


def mark_spoken(conv_id: str, step_index: int | None) -> None:
    if step_index is None:
        return
    try:
        TTS_DIR.mkdir(parents=True, exist_ok=True)
        STATE_PATH.write_text(
            json.dumps({"conversationId": conv_id, "step_index": step_index}),
            encoding="utf-8",
        )
    except Exception:
        pass


def main() -> None:
    mode = sys.argv[1] if len(sys.argv) > 1 else "stop"

    raw = ""
    try:
        raw = sys.stdin.read()
    except Exception:
        pass

    payload = {}
    if raw.strip():
        try:
            payload = json.loads(raw)
        except Exception:
            pass

    if mode == "pre":
        if payload.get("invocationNum") == 1:
            stop_current_speaker()
        print("{}")
        return

    reason = payload.get("terminationReason", "")
    log(f"stop event: reason={reason!r}, fullyIdle={payload.get('fullyIdle')!r}")
    if reason and reason not in ("NO_TOOL_CALL", "model_stop", "INJECTED_RESPONSE"):
        print('{"decision": "allow"}')
        return

    transcript_path = payload.get("transcriptPath", "")
    conv_id = payload.get("conversationId", "")
    if not transcript_path:
        print('{"decision": "allow"}')
        return

    step_index, raw_content = get_last_model_response(transcript_path)
    if not raw_content or already_spoken(conv_id, step_index):
        print('{"decision": "allow"}')
        return

    speech_text = clean_for_speech(raw_content)
    if not speech_text:
        print('{"decision": "allow"}')
        return

    mark_spoken(conv_id, step_index)

    try:
        TTS_DIR.mkdir(parents=True, exist_ok=True)
        LAST_TEXT_PATH.write_text(speech_text, encoding="utf-8")
        PROGRESS_PATH.unlink(missing_ok=True)
    except Exception as e:
        log(f"save last_text error: {e}")

    cfg = load_config()
    if not cfg.get("enabled", True):
        log(f"auto-TTS disabled; saved last_text ({len(speech_text)} chars) for manual Play")
        print('{"decision": "allow"}')
        return

    py_bin = VENV_PYTHON if VENV_PYTHON.exists() else Path(sys.executable)
    speak_py = SPEAK_SCRIPT if SPEAK_SCRIPT.exists() else (Path(__file__).resolve().parent / "speak.py")

    try:
        si = subprocess.STARTUPINFO()
        si.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        si.wShowWindow = 0

        subprocess.Popen(
            [str(py_bin), str(speak_py), str(LAST_TEXT_PATH)],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            startupinfo=si,
            creationflags=CREATE_NO_WINDOW,
            close_fds=True,
        )
        log(f"spawned speaker for step={step_index}, chars={len(speech_text)}")
    except Exception as e:
        log(f"spawn error: {e}")

    print('{"decision": "allow"}')


if __name__ == "__main__":
    main()
