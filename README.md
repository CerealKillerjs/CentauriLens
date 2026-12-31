# CentauriLens

[![Version](https://img.shields.io/github/v/release/CerealKillerjs/CentauriLens?label=version)](https://github.com/CerealKillerjs/CentauriLens/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/CerealKillerjs/CentauriLens/total)](https://github.com/CerealKillerjs/CentauriLens/releases)
[![MIT licence](https://img.shields.io/badge/licence-MIT-green)](LICENSE)
![Windows 10 and 11, x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4)
![Linux x64](https://img.shields.io/badge/Linux-x64-FCC624?logo=linux&logoColor=black)
[![Contributions welcome](https://img.shields.io/badge/contributions-welcome-brightgreen)](#contributing)

[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![RapidOcrNet 4.2.0](https://img.shields.io/badge/RapidOcrNet-4.2.0-004880?logo=nuget)](https://www.nuget.org/packages/RapidOcrNet/4.2.0)
[![Tesseract 5.2.0](https://img.shields.io/badge/Tesseract-5.2.0-004880?logo=nuget)](https://www.nuget.org/packages/Tesseract/5.2.0)
[![ONNX Runtime 1.29.0](https://img.shields.io/badge/ONNX%20Runtime-1.29.0-004880?logo=nuget)](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.29.0)
[![WebView2 1.0.4443.33](https://img.shields.io/badge/WebView2-1.0.4443.33-004880?logo=nuget)](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4443.33)
[![SkiaSharp 3.119.1](https://img.shields.io/badge/SkiaSharp-3.119.1-004880?logo=nuget)](https://www.nuget.org/packages/SkiaSharp/3.119.1)

**Press a key, select any part of your screen, then see what it is or translate it on the spot, without opening your browser.**

**1. Press `F7` and select an area**

![A Japanese web page with its text selected and the toolbar below the selection](docs/select.png)

**2. Press `T` and read it in your language**

![The same page with the selected text replaced by its English translation](docs/translate.png)

*Demo page made for this README. The screenshots were taken running the app under Wine, so fonts look slightly different on Windows.*

## What it does

Some text on your screen can't be selected: a video, a game, a scanned PDF, an image, an app in a language you don't read. CentauriLens works on the pixels, so it doesn't matter which program is showing them.

It stays in the notification area until you press `F7`. The screen freezes, you drag a rectangle, and you choose:

- **Information:** a panel opens next to the selection with what Google Lens knows about it: what it is, an explanation and similar results. Links open in the same panel, and one button moves the search to your browser.
- **Translate:** the translation is drawn over the original text, in the same place.
- **Copy:** the recognised text, its translation, the image or the translated image goes to the clipboard.

It translates into the 249 languages offered by Google Translate, and works out by itself which of their 31 scripts it is looking at. One capture can mix several:

![Eight lines in eight languages, and the same lines translated into Spanish in place](docs/captura.png)

*Top: Russian, Hindi, Korean, Arabic, Thai, Greek, Chinese and Vietnamese in one capture. Bottom: the same capture after pressing `T`.*

## Install

### Windows

1. Download the file ending in `Setup.exe` from the [latest release](https://github.com/CerealKillerjs/CentauriLens/releases/latest) and open it.
2. Leave **Start with Windows** ticked if you want the capture key ready as soon as you sign in.

It installs for your user only, so it doesn't ask for administrator rights. You can remove it from Windows Settings like any other app.

If you'd rather not install anything, download the file ending in `portable.zip`, unzip it anywhere and open `CentauriLens.exe`.

The information panel uses Microsoft Edge WebView2, which Windows 11 and nearly every Windows 10 already include; without it, results open in your browser.

The program isn't code-signed, so Windows may show a warning the first time: choose **More info**, then **Run anyway**.

### Linux

For 64-bit Intel/AMD computers. Get one of these from the [latest release](https://github.com/CerealKillerjs/CentauriLens/releases/latest):

- **Debian, Ubuntu, Mint and similar:** the `.deb` file. Install it with `sudo apt install ./centaurilens_*_amd64.deb`, then open CentauriLens from the applications menu.
- **Any other distribution:** the `.AppImage` file. Allow it to run (`chmod +x CentauriLens-*.AppImage`) and open it. It adds itself to the applications menu, unless the `.deb` is already installed.

How the hotkey and the capture work depends on your desktop:

| Desktop | Hotkey | Screen capture |
|---|---|---|
| Any desktop on X11 | `F7`, or the next free function key | Direct |
| GNOME on Wayland | `F7`, created as a GNOME custom shortcut and removed when you quit | GNOME asks for permission the first time |
| KDE Plasma on Wayland | Plasma asks you to choose or confirm the key | Plasma may ask for permission |
| Sway, Hyprland and others | Bind a key to `centaurilens --capturar` in your desktop's settings | Desktop portal, or `grim` if it is installed |

If you refused the capture permission by mistake on GNOME, run `flatpak permission-remove screenshot screenshot` (it resets that permission for every program) and try again. The information panel needs WebKitGTK (`libwebkit2gtk-4.1-0` on Debian and Ubuntu, installed with the `.deb`); without it, results open in your browser. On X11 desktops without modern tray icons, such as some XFCE setups, CentauriLens uses the classic system tray. If your desktop doesn't show tray icons, CentauriLens tells you when it starts; press `O` during a capture, or run `centaurilens --opciones`, to open the options. Some scripts need extra fonts to be displayed: `fonts-noto-core` and `fonts-noto-cjk` cover nearly all of them.

The interface is currently in Spanish only.

### Updates

CentauriLens checks GitHub once a day and tells you when there is a new version. Click the notice, or choose *Buscar actualizaciones* in the icon's menu, and it downloads the new version, checks it against the SHA-256 published by GitHub, installs it and opens again. Nothing is installed until you accept, and your settings are kept. The `.deb` asks for your password, because it is installed for the whole system. The AppImage is replaced in place, so its file name stays the same.

To stop the daily check, untick *Buscarlas cada día* in the same menu. Versions 1.3 and earlier don't have this feature: install a newer one by hand once.

## Use

| Key | Action |
|---|---|
| `F7` | Freeze the screen, then drag to select an area |
| `Enter`, `B` or `I` | Show or hide the information panel |
| `T` | Translate in place; press again to see the original |
| `C` | Copy the text, or the translation if it is showing |
| `Ctrl+C` | Copy the image, or the translated image if the translation is showing |
| `Esc` | Close |

If another program already uses `F7`, CentauriLens takes a free function key and tells you which one. Right-click its icon near the clock to change the key (*Tecla de captura*), change the target language (*Traducir a*, with a search box) or start it with Windows (*Iniciar con Windows*).

## How it works

```mermaid
flowchart LR
    A[Selected area] -->|Information| B[Panel in the capture] --> C[Google Lens]
    A -->|Translate| D[Find the lines] --> E[Identify the script] --> F[Read the text] --> G[Group into paragraphs] --> H[Google Translate] --> I[Draw over the original]
```

1. **Find the lines.** A PP-OCRv6 model locates the text. Thaana and Shan lines are then separated again by a method of our own, because the model breaks them up.
2. **Identify the script.** A small neural network trained for this project (`script.onnx`) chooses among 31 scripts for each line.
3. **Read the text.** Each script goes to the reader that suits it:

   | Reader | Used for |
   |---|---|
   | PP-OCRv6 | Latin, Chinese and Japanese |
   | PP-OCRv5 | Korean |
   | Tesseract | Vietnamese, Cyrillic, Greek, Arabic, Hebrew, the Indic scripts, Thai, Ethiopic and others |
   | `latin_ext_rec.onnx`, trained for this project | African languages with extra Latin letters, such as Yoruba, Igbo, Ewe and Bambara |
   | `rare_rec.onnx`, trained for this project | Tifinagh, N'Ko, Meitei, Thaana (Dhivehi) and Shan |

4. **Translate and draw.** Lines that belong together are joined into paragraphs, so that their sentences are translated whole. The result is painted over the original text.

### Accuracy

Reading was measured in 47 languages, with one clean, computer-rendered page of the Universal Declaration of Human Rights in each. Most had fewer than 4% of characters wrong. The weakest were Yiddish and Yoruba (about 7%), and Shan and Sinhala (about 5%). The remaining languages were not measured one by one.

Expect worse results with very small text, decorative fonts or busy backgrounds. Handwriting and vertical text may not work.

## Privacy

- Text is recognised on your computer.
- Translating sends only the recognised text to Google Translate.
- Asking for information sends the selected image to Google Lens. The panel is a small web view with its own cookies, separate from your browser, so Google may show its consent notice the first time. Its data is in `%LOCALAPPDATA%\CentauriLens\WebView` (on Linux, `~/.config/CentauriLens/web` and `~/.cache/CentauriLens`).
- The daily update check asks GitHub for the latest version. It sends nothing about you or your computer beyond what any web request does, and you can turn it off.
- Captures are never kept on disk. On Wayland the desktop hands them over as a file, which is deleted as soon as it is read. The only things saved are the panel's data and your settings, which are in `%APPDATA%\CentauriLens\config.json` (on Linux, `~/.config/CentauriLens/config.json`).

Search and translation use Google web endpoints that are not an official API, so they could change or limit requests at any time. This project is not affiliated with Google.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The models are included in the repository. On Windows:

```
git clone https://github.com/CerealKillerjs/CentauriLens.git
cd CentauriLens
dotnet publish App -c Release -o CentauriLens
```

To create the installer and the portable zip in `dist/`, you also need Python 3 and [NSIS 3](https://nsis.sourceforge.io/) on your PATH:

```
python installer/build.py
```

On Linux, `dotnet run --project Linux` opens the app and `Linux/empaquetar.sh` creates the `.deb` and the AppImage. The Tesseract libraries in `Linux/nativas/` are built by `compilar.sh`, in the same folder.

To try the updater without publishing a release, build with `-p:UpdateApi=http://127.0.0.1:8000/latest.json` and serve a file there with the same format as GitHub's [latest release API](https://docs.github.com/en/rest/releases/releases#get-the-latest-release). Release files must keep their name endings (`-Setup.exe`, `-portable.zip`, `_amd64.deb` and `-x86_64.AppImage`), because the updater finds them that way.

To see what the reader gets from an image, and its Spanish translation, without opening the app:

```
dotnet run --project Tests -- image.png
```

| Folder | Contents |
|---|---|
| `App/` | Tray icon, global hotkey and capture screen (WinForms) |
| `Linux/` | The same for Linux (Avalonia, X11 and desktop portals), with its packaging |
| `Core/` | Text recognition, paragraph grouping, translation, Google Lens and updates |
| `Core/models/` | Recognition models |
| `installer/` | Windows installer |
| `Tests/` | Command-line tool for checking recognition |
| `entrenamiento/` | Python scripts used to train and measure our own models |

## Contributing

Contributions are welcome, and you don't need to write code to help.

**Report a problem.** [Open an issue](https://github.com/CerealKillerjs/CentauriLens/issues/new) with your Windows version or Linux distribution and desktop, the steps to reproduce it and what you expected. If text is misread, attach the image, the language and the correct text. Issues are public, so check that the image shows nothing private.

**Send a change.**

1. For anything large, open an issue first so we can agree on the approach.
2. Fork the repository and create a branch from `main`.
3. Make one focused change. Code comments are in Spanish; English is fine too.
4. Check that the app builds and try it on Windows or Linux, whichever you changed. If you touched recognition, run `Tests` on a few images in different scripts and include the before and after.
5. Open a pull request that explains what changed and why.

**Good places to start:**

- Translate the interface into English and other languages.
- Test on several monitors, or with different display scaling.
- Improve Yiddish, Yoruba, Shan or Sinhala.
- Support vertical text.
- Make the training scripts easier to run: they still contain paths from the machine where they were written.

## Licence

CentauriLens is released under the [MIT licence](LICENSE): you can use, change and share it, as long as you keep the copyright notice. Contributions are accepted under the same licence.

The components below keep their own licences.

### Third-party components

| Component | Licence |
|---|---|
| .NET, ONNX Runtime, SkiaSharp, Avalonia, Tmds.DBus | MIT |
| AppImage runtime | MIT |
| libpng, zlib (Linux) | libpng, zlib |
| RapidOcrNet, PP-OCR models from PaddleOCR / RapidOCR | Apache-2.0 |
| Tesseract, tessdata_fast, indic-ocr/tessdata | Apache-2.0 |
| Leptonica | BSD-2-Clause |
| Avalonia WebView | MIT |
| Microsoft WebView2 SDK | BSD-3-Clause |
| NSIS (installer) | zlib/libpng |
| Visual C++ runtime | Microsoft redistributable |
