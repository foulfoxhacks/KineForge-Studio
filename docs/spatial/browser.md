# KineForge Spatial: browser (WEB-01..05)

`apps/browser/KineForge.Browser` is a small browser on Microsoft Edge WebView2. Spatial starts it
(`browser.open`, or **Add browser** in Studio) and shows its window as a panel through the same window
capture and controller input as any other window.

## Why WebView2, and how it is kept up to date
WebView2 is Microsoft's maintained Chromium engine. KineForge uses the Evergreen runtime that Windows
installs and updates, so security fixes arrive with Microsoft's updates rather than KineForge releases
(WEB-05). The renderer runs in its own sandboxed processes, which KineForge does not change. If it
crashes, the window shows a message and the page can be reloaded; the Spatial host and the tracking
engine are separate processes and are not affected.

The blueprint asks for off-screen GPU rendering (WEB-01). This version uses a normal desktop window
captured with Windows Graphics Capture instead, which needs no extra engine and reuses tested code. The
window is visible on the desktop while the browser is open.

## Privacy and security
- Its own profile in `%LOCALAPPDATA%\KineForge\browser\profile`, separate from Edge. **Add private
  browser** uses a throwaway profile in the temp folder, deleted when the window closes.
- Camera, microphone, location, clipboard reading and notifications: asked each time, default No,
  never remembered. Downloads are asked each time, default No, and show the file name, size and source.
- Pop-ups open in the same window only when the user clicked; others are blocked.
- Only `http` and `https` addresses open; `javascript:`, `file:` and `data:` typed into the address bar
  are refused.
- No bridge to KineForge or the PC: host objects, web messages, dev tools, autofill and password saving
  are off. Web pages never get desktop input beyond what the user's own controller sends to the window.
- Search uses DuckDuckGo (no account needed).

## Tested
Started in private mode with a temporary data folder, loaded a page, closed normally: the private
profile was deleted. Panel use in the headset is not verified.

## Not done
Tabs (each browser is one window), per-origin permission memory, home page and search engine settings.
