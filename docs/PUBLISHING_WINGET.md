# Підписання коду та публікація у WinGet

Документ описує підготовку релізного конвеєра для задачі
[#48](https://github.com/greenyarik0505-jpg/windows-tools/issues/48).

## 1. Безпечне зберігання сертифіката

Сертифікат (`.pfx`) та приватні ключі **ніколи** не додаються у репозиторій Git.
Для автоматичного підпису у GitHub Actions використовується один із двох варіантів:

- **Azure Trusted Signing (рекомендовано для open-source):** налаштовується OIDC (`azure/login@v2` + `azure/trusted-signing-action@v0`) через секрети GitHub Actions (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`).
- **Кодопідписний `.pfx` у секретах:** `SIGNING_CERT_BASE64` та `SIGNING_CERT_PASSWORD` декодуються лише у пам'ять кроку `windows-latest` і видаляються після виклику `signtool.exe`.

## 2. Підпис бінарників у релізі

Перед архівацією в `.github/workflows/release.yml` підписуються `WindowsTools.App.exe` та власні DLL:

```powershell
signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f "$env:RUNNER_TEMP\cert.pfx" /p "$env:SIGNING_CERT_PASSWORD" publish\win-x64\WindowsTools.*.dll publish\win-x64\WindowsTools.App.exe
```

## 3. Генерація маніфесту WinGet

Після виходу підписаного релізу на GitHub локально або в CI генерується набір YAML-маніфестів v1.6.0:

```powershell
.\scripts\new-winget-manifest.ps1 -Version v0.2.0 -X64InstallerPath .\artifacts\WindowsTools-0.2.0-installer-win-x64.zip -Arm64InstallerPath .\artifacts\WindowsTools-0.2.0-installer-win-arm64.zip
```

Отриману теку потрібно перевірити через `winget validate` та відкрити PR у репозиторій `microsoft/winget-pkgs`.
