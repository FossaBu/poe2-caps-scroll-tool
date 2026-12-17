# Poe2 Caps+scroll tool

Path of Exile 2 doesn't let you bind **Caps Lock** or **scroll up / scroll down**. This small Windows app turns them into keys the game does accept, so you can use them for skills, flasks or anything else.

![Settings window](screenshot.png)

## Download

1. Download the zip from the [latest release](../../releases/latest) and extract it to a folder of its own.
2. Open `Poe2 Caps+scroll tool.exe`. There is nothing to install.

Needs 64-bit Windows 10 or 11.

**Windows will probably warn you the first time.** The app isn't signed, so SmartScreen may say "Windows protected your PC". Some antivirus programs may also flag it, because it watches for Caps Lock and the scroll wheel and sends key presses. If you'd rather not trust a download, the whole program is one readable source file that you can [build yourself](#build-it-yourself).

## Use

1. With the app open, go to PoE2's key binding screen.
2. Pick an action and press Caps Lock or scroll. The game sees the replacement key.

The app runs from an icon by the clock. Windows may hide it under the **^** arrow.

- **Left-click** the icon for settings.
- **Right-click** it and choose **Close** to quit. Everything goes back to normal at once.

| Setting | Default | What it does |
|---|---|---|
| Caps Lock | `\` | Key sent when you press Caps Lock. Holding works too. |
| Scroll up | `]` | Key sent for each notch up. |
| Scroll down | `[` | Key sent for each notch down. |
| Toggle rebinds on/off | `F2` | Switches Caps Lock and scroll back to normal until you press it again. PoE2 won't see this key while the app is open, so pick another if you use F2 in the game. |
| Scroll cooldown | 150 ms | Each scroll direction triggers at most once in this time. `0` turns it off. |
| Scroll press length | 30 ms | How long each scroll press is held. Raise it if the game misses some. |
| Only when Path of Exile 2 is focused | on | Leaves Caps Lock and scroll alone in every other window. |

Set any key to **(no change)** to leave it alone. For example, do that for both scroll directions if you want to keep scroll zoom.

## Is this allowed?

**Grinding Gear Games has not approved this tool. Use it at your own risk.**

GGG's [published macro rules](https://www.pathofexile.com/developer/docs) are written for apps that use their API. They require macros to be triggered by hand and to do only one action each time. This tool is designed to fit that:

- One Caps Lock press sends one key. Holding it acts like holding a normal key.
- One scroll notch sends one key press at most.
- It has no timers that press keys for you, no sequences and no cursor movement.
- It doesn't read the screen, or the game's memory or files. It only asks Windows which window is in front.

To stay within the spirit of the rules:

- Don't use it with a free-spinning scroll wheel.
- Bind each key to a single action, and don't combine it with other macros.

## Troubleshooting

- **Works in the settings window but not in the game:** if PoE2 or Steam runs as administrator, run this app as administrator too.
- **Nothing happens in the game:** untick **Only when Path of Exile 2 is focused**. If that fixes it, please open an issue, because the game's window name may have changed.
- **One flick of the wheel triggers twice:** raise the scroll cooldown to about 250.

## Remove

Choose **Close** from the icon, then delete the folder. Settings are kept in an `.ini` file next to the app, and the app itself writes nothing to the registry.

## Build it yourself

Put the source files in a folder and run `build.cmd`. It uses the C# compiler that comes with Windows, so there is nothing to download.

## Licence

[MIT](LICENSE). This is a fan-made tool, not affiliated with or endorsed by Grinding Gear Games.
