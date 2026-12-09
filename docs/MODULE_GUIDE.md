# Як створити новий модуль WindowsTools

Цей посібник показує повний цикл створення модуля на прикладі еталонного модуля `WindowsTools.Modules.Tools`.

## 1. Створити проєкт модуля та проєкт тестів

1. Створіть теку `src/Modules/WindowsTools.Modules.<Name>/` та файл проєкту `WindowsTools.Modules.<Name>.csproj`.
2. Модуль має посилатися **лише** на `WindowsTools.Core` та `WindowsTools.Interop` (без посилань на `App` чи інші модулі).
3. Створіть тестовий проєкт `tests/WindowsTools.Modules.<Name>.Tests/` і додайте обидва проєкти до `WindowsTools.slnx`.

## 2. Додати локалізацію (`.resw`)

1. Створіть `Strings/en-US/Resources.resw` та `Strings/uk-UA/Resources.resw` у проєкті модуля.
2. У `.csproj` додайте копіювання ресурсів:
   ```xml
   <ItemGroup>
     <None Update="Strings\**\*.resw" CopyToOutputDirectory="PreserveNewest" />
   </ItemGroup>
   ```
3. У `StartAsync` зареєструйте `ReswStringResourceProvider` у `ILocalizationService` з областю, що дорівнює `Id` модуля.

## 3. Реалізувати `IModule`

1. Створіть клас `<Name>Module : IModule` зі стабільним нижньорегістровим `Id` (наприклад, `"tools"`).
2. У `ConfigureServices(IServiceCollection services)` зареєструйте внутрішні сервіси модуля.
3. У `StartAsync(CancellationToken ct)` завантажте налаштування через `ISettingsStore`, зареєструйте секцію флайауту через `ITrayHost.RegisterSection(...)` і запустіть таймери/хуки.
4. У `StopAsync(CancellationToken ct)` звільніть усі реєстрації, таймери, хуки й потоки — вимкнений модуль має споживати нуль ресурсів.

## 3a. Налаштування модуля та їх версії

Налаштування зберігаються через `ISettingsStore`: один JSON-файл на кожну секцію в `%AppData%\WindowsTools\settings\`.

1. Клас налаштувань реалізує `IVersionedSettings`. Поточну версію задайте значенням за замовчуванням: `public int SchemaVersion { get; set; } = 1;`.
2. Завантаження: `await settingsStore.LoadAsync("tools.keep-awake", new KeepAwakeSettings(), ct)`. Якщо файлу немає або він пошкоджений, повертаються значення за замовчуванням, а пошкоджений файл зберігається поруч як `<секція>.unreadable-<дата>.json`.
3. Нове поле можна додавати без міграції: у старих файлах воно просто матиме значення за замовчуванням.
4. **Перейменували поле або змінили його зміст?** Підніміть версію (`= 2`) і зареєструйте крок міграції в `ConfigureServices`:

   ```csharp
   services.AddSingleton<ISettingsMigration, KeepAwakeSettingsV1ToV2>();

   internal sealed class KeepAwakeSettingsV1ToV2 : ISettingsMigration
   {
       public string SectionId => "tools.keep-awake";
       public int FromVersion => 1;
       public void Migrate(JsonObject section)
       {
           section["Duration"] = section["DurationPreset"]?.DeepClone();
           section.Remove("DurationPreset");
       }
   }
   ```

   Сховище застосовує кроки по черзі (1→2→3…), записує оновлений файл, і повторно він уже не мігрує. Якщо якогось кроку бракує, використовуються значення за замовчуванням, а старий файл зберігається як резервна копія.
5. Покрийте міграцію тестом: запишіть у тимчасову теку файл старої версії та перевірте, що `LoadAsync` повертає правильні значення.

## 4. Зареєструвати модуль у `WindowsTools.App`

1. Додайте `ProjectReference` на новий модуль у `src/WindowsTools.App/WindowsTools.App.csproj`.
2. Додайте екземпляр модуля до `CreateModules()` у `src/WindowsTools.App/App.xaml.cs`.

## 5. Покрити тестами та перевірити

1. Напишіть юніт-тести без UI (логіка контролерів, таймерів, налаштувань).
2. Переконайтеся, що `LocalizationServiceTests` бачить ваші `.resw` файли й ключі `uk-UA` та `en-US` збігаються.
3. Запустіть `dotnet build`, `dotnet test` і `dotnet format --verify-no-changes`.
