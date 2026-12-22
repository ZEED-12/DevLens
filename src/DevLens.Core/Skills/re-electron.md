# re-electron | Open an Electron or web-based app | فتح تطبيق Electron
1. Find resources/app.asar beside the exe; devlens_binary on the .asar lists it.
2. Ask the user to press "Copy the whole program" in DevLens; then it is a normal project for devlens_context and devlens_outline.
3. Read package.json (main, dependencies), then the main process, preload, IPC channel names, then the renderer.
4. Security points: nodeIntegration, contextIsolation, shell.openExternal with outside input, update URL.
Minified code: search by string and API, not by variable name.
