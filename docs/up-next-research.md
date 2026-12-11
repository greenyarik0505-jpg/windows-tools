# Дослідження: наступні треки (Up next) в Island

Issue: [#42 — Island: наступні треки (Up next)](https://github.com/greenyarik0505-jpg/windows-tools/issues/42)

## Висновок

Системний API медіасесій Windows (`GlobalSystemMediaTransportControlsSessionManager` / SMTC) **не надає** черги відтворення жодного плеєра: у публічному контракті є лише поточний трек (`Title`, `Artist`, `AlbumTitle`, `TrackNumber`, `AlbumTrackCount`), обкладинка, позиція на шкалі часу та кнопки транспорту.

У WindowsTools для базових SMTC-сесій блок «Далі в черзі» має бути **повністю прихованим** (`Visibility.Collapsed`), щоб не показувати порожній інтерфейс і не запускати фонове опитування. Черга може показуватися лише тоді, коли конкретний адаптер плеєра явно повертає список наступних треків (`MediaTrackInfo.UpNextTracks`).

## Оцінка підтримки плеєрів у Windows

| Плеєр / джерело | Канал Windows за замовчуванням | Чи доступна черга «Up next» | Як можна отримати і які обмеження |
|---|---|---|---|
| Браузери (Chrome, Edge, Firefox — YouTube Music, SoundCloud тощо) | Лише SMTC | Ні | SMTC віддає тільки активну вкладку й поточний трек; доступ до DOM/черги вкладки без розширення браузера неможливий |
| Spotify (десктоп / веб) | Лише SMTC | Частково (через мережевий API) | Локального IPC без сторонніх хаків немає; офіційний Web API (`GET /v1/me/player/queue`) вимагає OAuth-авторизації користувача, Client ID та мережевого запиту за згодою |
| Apple Music (Windows 11) | Лише SMTC | Ні | Новий UWP/WinUI-клієнт не надає COM-інтерфейсу черги (на відміну від старого класичного iTunes COM) |
| VLC Media Player | SMTC | Опційно | Працює лише якщо користувач вручну увімкне HTTP-інтерфейс Lua та вкаже пароль (`localhost:8080/requests/playlist.json`); за замовчуванням вимкнено |
| foobar2000 / AIMP / MusicBee | Лише SMTC | Лише через плагіни | Потребує встановлення окремих плагінів користувачем |
| Системні плеєри Windows (Медіаплеєр) | Лише SMTC | Ні | Публічного COM/WinRT API для читання поточної черги відтворення немає |

## Прийнята архітектура в Island

1. У `MediaTrackInfo` додано необов'язковий список `IReadOnlyList<string>? UpNextTracks` (порожній / `null` для всіх звичайних SMTC-сесій).
2. У `MediaExpandedView` блок черги керується перевіркою `MediaTrackInfo.ShouldShowUpNext(track)`: якщо плеєр не надав наступних треків, контейнер має `Visibility.Collapsed` і не займає місця в картці.
3. Модуль не робить несанкціонованих мережевих запитів, не читає локальні бази плеєрів і не створює додаткових таймерів чи хуків для опитування черги.

## Джерела

- [GlobalSystemMediaTransportControlsSession — Microsoft Learn](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssession): клас надає стан відтворення, шкалу часу й метадані поточного треку, але не список наступних елементів черги.
- [GlobalSystemMediaTransportControlsSessionMediaProperties](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmediaproperties): доступні лише властивості активного медіаелемента (`Title`, `Artist`, `AlbumTitle`, `TrackNumber`, `AlbumTrackCount`, `Genres`).
