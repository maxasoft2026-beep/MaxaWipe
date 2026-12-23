# MaxaWipe

**MaxaWipe** is a free Windows program that removes the traces Windows and other programs leave on your disk — and uninstalls programs without leftovers.

*Български — по-долу.*

## Features
- **General cleanup** for all programs: temporary files, thumbnail and icon cache, Prefetch, Recent items, Jump Lists, Recycle Bin (optional secure overwrite), crash reports.
- **Programs tab**: reads the list of installed programs (classic and Microsoft Store) and shows what can be cleaned for each one — cache, history, logs, cookies and sign-ins, saved passwords (never selected by default, with a red warning).
- **Known-programs database**: browsers, Office, Acrobat, media players, archivers, Notepad++, Viber (without chats) and more.
- **Unknown-cache finder**: shows cache folders the program does not know yet; you decide.
- **Full uninstall** (single or batch): optional restore point → the program's own uninstaller → leftovers search (folders, registry, services, scheduled tasks, shortcuts, autostart). Shared components (Visual C++, .NET) are never touched.
- **Dry run first**: everything that would be deleted is shown before anything is deleted.
- English and Bulgarian, light and dark theme, installer and portable version.
- No telemetry, no ads. The only internet connection is the check for a new version (once a day, can be turned off; sends only the program name and version). Updates are installed only with a valid MaxaSoft signature.

What it does **not** touch: pagefile and hibernation file.

## Download
Signed installer and portable version: [Releases](../../releases) and [maxasoft.app](https://maxasoft.app/).

## Build
Requirements: Windows 10/11 x64, .NET SDK 10, Inno Setup 6.

```powershell
dotnet test tests\MaxaWipe.Tests
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1        # unsigned
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Sign  # signed (maintainer only)
```

## License
MIT — see [LICENSE](LICENSE). Security issues: see [SECURITY.md](SECURITY.md).

Published by **MaxaSoft** · author Ognyan Zdravkov.

---

## Български
**MaxaWipe** е безплатна програма за Windows, която чисти следите, които Windows и програмите оставят на диска, и деинсталира програми без остатъци. Преди всяко триене показва какво ще бъде изтрито. Без телеметрия. Свързва се с интернет само за да провери за нова версия (веднъж на ден, може да се изключи; изпраща само името и версията си). Готовите файлове (подписани) са в [Releases](../../releases) и на [maxasoft.app](https://maxasoft.app/).
