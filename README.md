# Antigravity TTS — Portable Voice Controller (`Pre-release v1.0`)

> **100% Portable & Open-Source** floating dark voice controller and streaming TTS engine for **Google Antigravity IDE** on Windows.  
> Лёгкий портативный голосовой пульт и потоковый движок авто-озвучки ответов **Google Antigravity** для Windows — без мутных инсталляторов, с открытым кодом прямо внутри архива, подключением **OpenRouter Free TTS** в 1 клик и докачкой оффлайн-моделей по запросу.

---

## 🇷🇺 Описание на русском

### Что умеет Antigravity TTS (`v1.0.0-pre`)
- **Тёмный плавающий мини-пульт (`TTS_Control.exe`, ~50 КБ):** висит поверх окон, не занимает панель задач, управляется в 1 клик:
  - **Авто-озвучка (Вкл/Выкл)** — автоматически читает новые ответы агента в Antigravity (вырезая полотна кода, таблицы, эмодзи и псевдографику).
  - **Play / Пауза** — мгновенная пауза и возврат через нативный Windows `winmm.dll` (MCI) без сторонних плееров.
  - **Продолжить с последнего предложения (`|▶`)** — трекинг позиции прямо во время речи! При смене голоса/модели на лету пульт **не сбрасывает текст в начало**, а подхватывает новым голосом с откатом на 1 предложение назад.
  - **Стоп** и **Сначала (`|◀`)** (с умным локальным аудио-кэшем, который сохраняется строго при 100% успешном синтезе).
- **6 движков озвучки с бесшовным авто-дочитом (Fallback):**
  1. **OpenRouter (Free) — `Fish Audio S3 Pro`:** 6 отобранных живых русских дикторских голосов (3 женских + 3 мужских) абсолютно бесплатно (`$0`). Подключается **в 1 клик через браузер (OAuth PKCE)** прямо из окна настроек пульта!
  2. **Google Gemini 3.8 Flash Lite TTS:** фирменные голоса `Puck`, `Charon`, `Fenrir`, `Kore`, `Aoede` (крупные чанки без ошибок `HTTP 429`).
  3. **Google Translate (`gTTS` — потоковый)** и **Microsoft Edge Neural** — работают **сразу из коробки вообще без API-ключей** (со встроенным фиксом зависаний IPv6 в Windows).
  4. **Silero v4 (`48 000 Гц`, оффлайн)** и **Piper TTS (оффлайн)** — работают полностью без интернета, со встроенным техническим словарём (`FastAPI`, `PyWebView`, `OpenRouter`, `STM32`, `I2C`, валюты `₪` / `$`, `camelCase` и дроби). В архив не вшиты — **докачиваются с официальных репозиториев прямо по клику на голос в ПКМ-меню** с полосой загрузки!
  - *Бесшовный резерв:* если облачный движок упёрся в лимит или моргнул интернет, оставшиеся абзацы без проглатывания текста автоматически дочитывает резервный движок.

### Прозрачность, безопасность и проверка кода (100% Portable)
- **Никаких установщиков и скрытых DLL:** в архиве лежат `TTS_Control.exe`, батник `build.bat` и папка `src/` с полным открытым кодом (`TTS_Control.cs`, `speak.py`, `hook_stop.py`).
- **Соберите `.exe` сами за 1 секунду:** не доверяете готовым `.exe`? Удалите `TTS_Control.exe`, откройте `src\TTS_Control.cs` любым блокнотом, проверьте код и запустите `build.bat` — он скомпилирует свежий `TTS_Control.exe` штатным компилятором `csc.exe`, встроенным в любую Windows 10/11.
- **GitHub Build Attestation & SHA256:** каждый релиз собирается публично на серверах GitHub Actions с криптографическим подтверждением происхождения (`attest-build-provenance`) и SHA256-хэшами для проверки на VirusTotal.
- **Ваши ключи остаются только у вас:** API-ключи никогда не зашиты в программу — они хранятся локально только в вашей папке `%USERPROFILE%\.gemini\config\tts\`.

### Быстрый старт (за 30 секунд)
1. Требуется установленный **Python 3.10+** на Windows 10 / 11.
2. Скачайте и распакуйте `Antigravity-TTS-Portable.zip` в любую удобную папку.
3. Запустите **`TTS_Control.exe`**. При первом старте откроется окно настройки:
   - Нажмите **«⚡ Подключить к Antigravity»** (пульт сам создаст `venv`, поставит `edge-tts`, `gTTS`, `google-genai` и аккуратно пропишет хук в `%USERPROFILE%\.gemini\config\hooks.json`).
   - *(По желанию)* Нажмите **«🔗 Подключить OpenRouter в 1 клик через браузер»** -> нажмите *Allow* на странице OpenRouter (можно выставить лимит `$0` или `$0.50` чисто под `:free` модели) -> ключ прилетит в пульт автоматически!
4. Кликните **правой кнопкой мыши (ПКМ)** по пульту для выбора нейросети, голоса, скорости или скачивания оффлайн-голосов `Silero 48k` / `Piper`.

---

## 🇬🇧 English Overview

### Key Features (`Pre-release v1.0`)
- **Zero-Installer Transparent Portable Package:** ships as a tiny ZIP containing `TTS_Control.exe` (~50 KB native WinForms app, zero third-party DLLs), `build.bat` (1-second self-rebuild using Windows' built-in `.NET csc.exe`), and full readable source code in `src/`.
- **6 Streaming Engines (`Producer -> Queue -> WinMM MCI Consumer`):**
  - **OpenRouter Free TTS (`fish-audio/s3-pro:free`)** with fixed narrator voice IDs and **1-Click Browser OAuth PKCE** key provisioning.
  - **Google Gemini 3.8 Flash Lite TTS** (`gemini-3.8-flash-lite-tts`).
  - **Zero-key out-of-the-box engines:** chunked `gTTS` & `Edge Neural` (with Windows broken-IPv6 blackhole bypass).
  - **On-Demand Offline Neural TTS:** **Silero v4 (48 kHz)** and **Piper ONNX** — lightweight repo, models download on click right from the context menu with a progress bar.
- **Live Sentence Tracking & Resume (`|▶`):** tracks exact playback progress via MCI millisecond telemetry; switching voices mid-speech resumes seamlessly from 1 sentence back instead of restarting from scratch.

### Quick Start
1. Ensure **Python 3.10+** is installed on Windows 10/11.
2. Extract `Antigravity-TTS-Portable.zip` anywhere and run **`TTS_Control.exe`**.
3. In the first-run wizard, click **Connect to Antigravity** (auto-creates `venv` and registers the hook in `%USERPROFILE%\.gemini\config\hooks.json`) and optionally click **1-Click OpenRouter OAuth**.
4. Right-click anywhere on the floating controller to switch voices, speeds, or API keys.

---

## License
Released under the [MIT License](LICENSE).
