# Архітектура

## Огляд

```
┌──────────────────────── WindowsTools.App (WinUI 3) ────────────────────────┐
│  трей-іконка · флайаут · вікно налаштувань · composition root (DI)          │
└───────────────┬────────────────────────────────────────────────────────────┘
                │ реєструє та вмикає/вимикає
┌───────────────▼───────────────┐
│  Modules.*  (по проєкту кожен) │   Audio · Monitor · Switcher · Snap · Clipboard
│  не знають один про одного     │   Capture · Island · Agents · Input · Display · Cleaner · Tools
└───────────────┬───────────────┘
                │ залежать лише від
┌───────────────▼───────────────┐      ┌─────────────────────────────┐
│  WindowsTools.Core             │─────▶│  WindowsTools.Interop       │
│  IModule, ISettingsStore,      │      │  CsWin32, COM-обгортки      │
│  IHotkeyService, IHookService, │      │  єдине місце з unsafe       │
│  ITrayHost, логування          │      └─────────────────────────────┘
└────────────────────────────────┘
```

## Контракт модуля (заморожено у фазі 0)

```csharp
public sealed record ModuleMetadata(
    string Name,
    string Description,
    string? IconGlyph = null,
    bool IsExperimental = false,
    bool RequiresAdmin = false,
    bool EnabledByDefault = false);

public interface IModule
{
    string Id { get; }                       // "audio", стабільний, використовується в налаштуваннях
    ModuleMetadata Metadata { get; }         // назва, опис, іконка, IsExperimental, RequiresAdmin, EnabledByDefault
    void ConfigureServices(IServiceCollection services);
    Task StartAsync(CancellationToken ct);   // ставить хуки, таймери, вікна
    Task StopAsync(CancellationToken ct);    // звільняє ВСЕ; після цього модуль коштує нуль
}
```

Модуль додатково може надати: сторінку налаштувань, секцію у флайауті трея, гарячі клавіші,
«активність» для Island. Усе це — через інтерфейси `Core`, а не прямі посилання на `App`.

## Наскрізні сервіси Core

| Сервіс | Навіщо |
|---|---|
| `ISettingsStore` | JSON у `%AppData%\WindowsTools\`, окремий файл на модуль, версіонування схеми |
| `IHotkeyService` | реєстрація глобальних гарячих клавіш, виявлення конфліктів між модулями |
| `IHookService` | один низькорівневий хук клавіатури/миші та WinEvent на весь застосунок |
| `ITrayHost` | іконка, контекстне меню, флайаут |
| `IActivityHub` | модулі публікують «активності» (таймер, запис екрана), Island їх показує. Структуровані дані (токени, модель, час, вартість) — у `ActivityDescriptor.Metadata` з ключами `ActivityMetadataKeys`, а не в локалізованому `Subtitle`; зведення за день — активність із `Kind = daily-summary` |
| Логування | `Microsoft.Extensions.Logging`, файл із ротацією, без персональних даних |

## Windows API за модулями

| Модуль | Основні API |
|---|---|
| Audio | Core Audio: `IAudioSessionManager2`, `ISimpleAudioVolume`, `IMMDeviceEnumerator` |
| Monitor | PDH/perf counters, DXGI/`D3DKMT` для GPU, LibreHardwareMonitorLib для температур і вентиляторів (admin) |
| Switcher | `EnumWindows`, DWM thumbnails (`DwmRegisterThumbnail`), `SetForegroundWindow` |
| Snap | `SetWinEventHook`, `SetWindowPos`, `MonitorFromWindow`, DPI-aware координати |
| Clipboard | `AddClipboardFormatListener`, формати text/html/image/files |
| Capture | `Windows.Graphics.Capture`, Media Foundation для запису, `Windows.Media.Ocr`, Win2D для анотацій |
| Island | завжди-зверху layered-вікно, `GlobalSystemMediaTransportControlsSessionManager`, `UserNotificationListener` |
| Agents | журнали сесій CLI-агентів у профілі користувача (також у WSL), named pipe для подій хуків, Credential Manager для токенів |
| Input | низькорівневі хуки миші й клавіатури, `SendInput`, Raw Input для тачпада |
| Display | DDC/CI (`SetVCPFeature`), WMI-яскравість, `Windows.Devices.Radios` |
| Cleaner | Known Folders, реєстр Uninstall, `winget` CLI для оновлень |
| Tools | `SetThreadExecutionState` (keep-awake), піпетка через `GetPixel`/capture |

## Додавання Win32 API

1. Додай точну назву Win32 API або типу до `src/WindowsTools.Interop/NativeMethods.txt`.
2. Збери `WindowsTools.Interop`: CsWin32 згенерує типи та `PInvoke`-обгортки. Використовуй їх у `Interop`; модулі мають викликати лише обгортку з `Interop`.
3. Для власних ресурсів повертай `SafeHandle`. Використовуй згенеровані CsWin32 safe-handle API, якщо вони відповідають парній функції звільнення. Для інших kernel object handles використовуй `SafeKernelHandle` тільки тоді, коли документація API вказує `CloseHandle` (GUI/user хендли на кшталт `HWND`, `HICON`, `HMENU` та `HHOOK` не можна класти в `SafeKernelHandle`, бо вони мають власні функції звільнення).
4. Додай тест обгортки в `tests/WindowsTools.Interop.Tests`; Win32-залежність ізолюй, якщо тест перевіряє лише життєвий цикл керованого handle.

Не оголошуй ручні `[DllImport]` або `LibraryImport` у solution. Небезпечний код і прямі виклики згенерованих API залишаються в `WindowsTools.Interop`.

## Локалізація

Усі рядки інтерфейсу зберігаються у файлах `.resw` для двох культур: `uk-UA` та `en-US`.

- `WindowsTools.App` тримає власні рядки у `src/WindowsTools.App/Strings/<culture>/Resources.resw` (область `app`).
- Кожен модуль тримає власні рядки у `src/Modules/WindowsTools.Modules.<Name>/Strings/<culture>/Resources.resw` та реєструє `ReswStringResourceProvider` у `ILocalizationService` (область дорівнює `IModule.Id`).
- Щоб додати новий рядок: додайте `<data name="Key" xml:space="preserve"><value>...</value></data>` одночасно в обидва файли `uk-UA/Resources.resw` і `en-US/Resources.resw` та отримуйте його через `ILocalizationService.GetString(scope, key)`.
- Якщо переклад для `uk-UA` відсутній, `ILocalizationService` автоматично повертає значення з `en-US`.
- Тести у `WindowsTools.Core.Tests` перевіряють, що набори ключів у `uk-UA` та `en-US` збігаються.

## Рішення, які вже прийнято

- **Unpackaged**, а не MSIX: потрібні глобальні хуки, запуск helper-процесу з admin, вільне розташування файлів.
- **Один процес** + опційний elevated helper. Модулі — не плагіни з динамічним завантаженням, а проєкти в solution.
- **Без Rust/C++** на старті. Перегляд — лише через ADR із замірами.

Нові суттєві рішення фіксуємо як `docs/adr/NNNN-назва.md` (контекст → рішення → наслідки).
