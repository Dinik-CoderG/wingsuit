<p align="center"><img src="docs/banner.png" alt="Wingsuit: an AI that uses your Windows PC, and asks before anything risky" width="100%"></p>

# Wingsuit: Skydive for Windows, open source

**An AI that uses your Windows PC, and asks before anything risky.** Type or speak a task; the AI looks at the screen, then clicks and types for you. Wingsuit is a free, open-source alternative to OpenAI's Skydive and to Freefall, built natively for Windows. It works with Claude, OpenAI, Gemini, OpenRouter or a local model, using your own API key.

<p align="center"><img src="docs/panel.png" alt="The Wingsuit panel after a finished task" width="440"></p>

Wingsuit is an independent project. It is not affiliated with OpenAI or with the Freefall project.

> **Read this first**
> - **It controls your real mouse and keyboard.** A wrong click is a real click. Start with low-stakes tasks.
> - **Screenshots of your screen are sent to the AI provider you choose,** unless you use a local model (Ollama or LM Studio). Close anything private first.
> - **This is an early preview,** tested by hand on one Windows 11 PC. Expect bugs. Emergency stop is **Ctrl+Alt+Q**.

## What it can do

- **Voice or typing.** Hold a key and speak, or switch on **Keep listening** and give one command after another hands-free.
- **Conversation.** It answers questions, asks when a request is unclear, and takes follow-ups such as "now type hello" or "no, the other tab".
- **Any AI model.** Claude, OpenAI, Gemini, OpenRouter, or a local model through Ollama or LM Studio.
- **Asks before risky steps,** and names the button it is about to press.
- **Keyboard first.** It uses Windows, browser and editing shortcuts before reaching for the mouse, which is faster and more reliable.
- **Waits only as long as needed.** It watches the screen and the network to tell when an app or page has finished loading.
- **Your choice of speaking key, speech model and approval mode,** all in Settings.

## Run it

**From a release (no .NET needed):** download the zip from the Releases page, unzip it, and run `Wingsuit.exe`. A release can be older than the source code here; build from source for the newest features. It is not code-signed, so Windows SmartScreen warns the first time; choose **More info**, then **Run anyway**, if you trust the download.

**From source:** install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then in this folder run:

```
dotnet run -c Release
```

Then paste your API key in Settings (it opens by itself the first time) and type a task, or hold **Right Ctrl** and speak.

To build the release folder yourself, double-click `build-release.bat`.

## AI providers

| Provider | Key needed | Notes |
|---|---|---|
| Claude (Anthropic) | Yes | Recommended. Most accurate in testing |
| OpenRouter | Yes | One key for many models. Small free models are unreliable |
| OpenAI, Google Gemini | Yes | Not yet tried against the live service |
| Ollama, LM Studio | No | Local. Screenshots stay on your PC. Not yet tried live |
| Custom | Optional | Any OpenAI-compatible server |

The model must accept images and support tool calling.

<p align="center"><img src="docs/settings.png" alt="Wingsuit settings: provider, model, approval mode, voice and API key" width="440"></p>

## Voice

Hold **Right Ctrl**, say the task, release. Speech is turned into text on your PC by a local Whisper model, downloaded once; audio is never saved or uploaded. Settings has the voice language and a list of names and words to recognise.

**Voice accuracy** in Settings picks the speech model:

| Option | Download | Trade-off |
|---|---|---|
| **Fastest** | about 75 MB | Quickest, but mishears names and less common words more often |
| **Balanced** (default) | about 140 MB | A good middle for everyday commands |
| **More accurate** | about 470 MB | Best with names and accents, and the slowest |

**Voice control** in Settings chooses how listening starts and stops:

| Option | How it works |
|---|---|
| **Hold the key to speak** (default) | Listens only while the speaking key is held |
| **Keep listening** | Tap the speaking key once. Each time you speak and then pause, that is a command. Tap again to stop listening |

**Speaking key** in Settings changes the key from Right Ctrl to Right Shift, Right Alt, F8, F9, Insert, Pause or Scroll Lock, which helps on laptops with no Right Ctrl. Wingsuit only watches the key, so it still does its usual job in the app in front; keys that do nothing on their own, such as Right Ctrl or Right Shift, work best.

With **Keep listening**, anything the microphone hears clearly can become a command, including other people or a video, so use it in a quiet room. The microphone is closed while a task is running. To stop, tap the speaking key, say "stop listening", or use the emergency stop.

## Speed

Most of the time in each step is the AI model thinking. These help:

- **Pick a faster model**, such as Claude Haiku, for simple commands.
- **Voice accuracy** set to *Fastest* shortens the pause between speaking and acting, at some cost in accuracy.
- **Screenshot size** in Settings: *Smaller (faster)* sends a lighter image. Small on-screen text gets harder for the model to read, so switch back if it starts missing things.
- Wingsuit has no fixed pauses. After each action it watches the screen, incoming network data and the window title, and looks as soon as all three go quiet. A fast connection is read quickly; a slow one gets the time it needs, up to 6 seconds. The Activity log shows the time for each step and for the whole command.

## Approval modes

| Mode | What asks |
|---|---|
| **Smart** (default) | Typing, Enter and other keys that change things, drags, and running anything unusual from the Run dialog. Looking, scrolling, ordinary clicks and opening common apps run on their own |
| **Ask every step** | Everything |
| **Full control** | Nothing, except the always-ask rules below |

**Always asks, in every mode:** a click on a button named Send, Delete, Pay, Submit, Sign out or similar, shown by name (`CLICK "Send"`), and typing into a command window.

Approve with the button or **Ctrl+Alt+Y**, deny with **Ctrl+Alt+N**.

<p align="center"><img src="docs/approval.png" alt="Approval card asking before a click on Send" width="440"></p>

## Safety features

- **Emergency stop:** Ctrl+Alt+Q anywhere.
- **Protected windows:** if a window title contains a blocked word (bank, password manager, payment app), the task stops before a screenshot is taken. Edit the list in `blocked.txt`.
- **Right window only:** before typing, it checks the window in front is still the one the AI last saw.
- **Pauses when stuck:** repeated steps, repeated failures or endless waiting stop the task.
- **Hidden panel:** the Wingsuit panel is left out of screenshots.
- **Encrypted keys:** API keys are encrypted with Windows DPAPI for your Windows account.

## What it does not protect against

- **Clicks on unnamed or foreign-language buttons.** The always-ask rule reads button names in English only. An icon with no name, a label in another language, or a harmful link with an innocent name is clicked without asking in Smart mode. Use **Ask every step** when that matters.
- **Prompt injection.** Text on a web page, email or document can try to trick the AI.
- **Background tabs.** The protected-window check reads window titles only.
- **Passwords.** The AI is told not to type them; this is not technically blocked.

## Where your data lives

`%LOCALAPPDATA%\Wingsuit` holds your encrypted keys, settings, the protected-window list, the speech model and the activity logs. Nothing else is stored, and no screenshots are saved.

## Licence

MIT. See `LICENSE`.
