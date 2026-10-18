# SoundTaskbar — project context

> **Для агента:** читай этот файл в начале каждой сессии и перед тем как контекст закончится.
> После значимых изменений обновляй разделы «Текущее состояние» и «Следующие шаги», затем коммить.

## Продукт

Windows-приложение: медиа-контролы **на полосе таскбара** (слева от трея) для музыки и видео.

Показывает: обложку, title / artist, prev · play/pause · next, прогресс + время, per-app volume (клик → слайдер, без master volume).

Источники: Spotify, Яндекс Музыка, браузерное видео и любой SMTC-плеер.

## Стек

| Слой | Технология |
|------|------------|
| UI | C# / WPF, `.NET 8`, TFM `net8.0-windows10.0.19041.0` |
| Медиа | `GlobalSystemMediaTransportControlsSessionManager` |
| Хост | full-taskbar child + `SetWindowRgn` (`TaskbarHostService`) |
| Громкость | NAudio Core Audio (`AppVolumeService`) |
| Решение | `SoundTaskbar.sln` → `src/SoundTaskbar` |

## Запуск

```powershell
cd C:\Users\dima4ka\Documents\VScode\SoundTaskbar
dotnet run --project src/SoundTaskbar
# портативный exe:
dotnet publish src/SoundTaskbar -p:PublishProfile=win-x64   # → dist\SoundTaskbar.exe
```

Правый клик → автозапуск / перезапуск / выход. Mutex одного экземпляра. Автозапуск пишет `HKCU\...\Run` только для published exe (не Debug/`dotnet run`).

## Архитектура (карта файлов)

```
App.xaml(.cs)              mutex, autostart, errors.log, restart
MainWindow.xaml(.cs)       content-морфы (swap/track-skip/volume) + state dispatch
MainWindow.Motion.cs       chip adapters + `TransitionCoordinator` → `LayoutDirector`
Motion/                    универсальный layout engine (без WPF-сценариев):
                           LayoutFrame, MotionClock, MotionQueue, Motion фазы,
                           LayoutDirector, LayoutScenarios, resolver/coordinator,
                           ILayoutSurface, IChipSurface, LayoutHooks
ViewModels/
  WidgetState*.cs          immutable state + единственный planner двух видимых chip
  MediaViewModel.cs        SMTC refresh, primary timeline, demote, track-skip arm, volume
  DiscordViewModel.cs      Discord process gate + mute/deafen/speak VU + Discord volume
  SideSessionViewModel.cs  parked chip state + local timeline clock + volume
  PairLayoutPlanner.cs     sticky primary/side для ровно 2 playing
Services/
  MediaSessionService.cs   SMTC map, capture, transport, artwork decode
  AppVolumeService.cs      per-app volume/peak + IsAppRunning (кэш имён процессов)
  DiscordRpcService.cs     Discord IPC StreamKit auth + voice settings/speaking
  LyricsService.cs         synced lyrics via lrclib.net (LRC)
  TaskbarHostService.cs    child на Shell_TrayWnd + region/reveal
  TaskbarAppearanceService.cs  tray sample → light/dark + accent
  StartupService.cs        HKCU Run
Controls/                  MarqueeText, PlayPauseIcon, TransportIcon
Helpers/                   AppIconLoader, MediaKindHelper, MediaSourceFormatter, TextMeasure, RelayCommand
Native/NativeMethods.cs    P/Invoke только для host + appearance
```

### Потоки данных

1. SMTC `Changed` / `TimelineChanged` → `MediaViewModel.RefreshAsync` (coalesce через `SemaphoreSlim`).
2. Full capture = props+art параллельно; light = playback/timeline.
3. `ApplyAll` на UI: filter parkable → playing set → `WidgetStatePlanner` (не более 2 chip).
4. Локальные часы: primary `_uiTicker` 50ms; side `TickTimelineClock`; volume `_volumeTicker` 33ms.
5. Layout-блоки: desired `WidgetState` → `TransitionCoordinator` → resolver/shared primitives → `LayoutDirector`/`MotionQueue`. Переходы последовательны; updates coalesce до последнего target.

## Целевое поведение UI

| Режим | Вид |
|-------|-----|
| Single | ширина ~310, marquee, VU, volume open → dissolve имени/времени в прогресс |
| Single base | правый chip ~310, без левого дополнения |
| pause+play base | правый chip сжат на `PausePlayTrim`; paused chip добавляется отдельной следующей фазой |
| play+play base | правый chip сжат на `PlayPlayExtraTrim`; playing/lyrics/notice chip добавляется отдельной следующей фазой |
| Нет сессии | pill-иконка + wipe к трею (`RevealFraction`); grace пустых 900ms |
| Divider swap | vertical cube art/title/artist/icon; seek glyphs; slash-morph time; orange lerp |
| Audio next/prev | art cube-roll; title/artist slide; timeline slash-morph (как swap); video = seek-only |
| Lyrics mode | меню «Показать текст»; side-чипы скрыты; shell как play+play; одна строка слева (без скобок), cube ScaleY при смене; LRCLIB |

## Важные ограничения Win11

- Маленький child `Shell_TrayWnd` прячется под XAML-слоем таскбара.
- Рабочий путь (FluentFlyout-style): child на **весь** таскбар + `SetWindowRgn` только на полосу виджета.
- Win+D / cloak hooks **откатывались** (ломали отрисовку) — не возвращать без отдельного плана.
- Style/exstyle и `SetWindowPos` писать только при реальном изменении.

## Текущее состояние (после аудита perf)

### Поведение — работает

- Cold start: `_layoutReady` после `SettleColdStartLayout` (2× Loaded).
- Геометрия правого chip имеет только `Single`, `PausedPlay`, `PlayPlay` (`RightChipBase`); других базовых состояний нет.
- Левый chip — отдельное дополнение: сначала transition приходит в нужный right base, затем показывает дополнение.
- Две paused-сессии не создают отдельный layout: остаётся `Single`.
- **Временно:** структурные анимации блоков отключены (`SnapBlockLayout`, `Animate: false`).
- Content-анимации работают: divider cube-swap, track-skip cube/slide, timeline slash-morph, lyrics line rise.
- Ширины как в релизе **v0.2.0**: single=310, pause+play primary=282, play+play primary=250; lyrics+play = play+play.
- Переходы режимов: PresentationState всегда enqueue в coordinator (не дропается); shell width форсится по `WidgetMode`; video-notice авто-закрытие через ~2.2s.
- SoftResize parked chip мгновенный. Volume slider и collapse имени/времени синхронизированы.
- play+play→pause+play: `SnapParkedChipAgainstDivider` сжимает host и Right-align к divider.
- Prev/next: `PollTrackSkipAsync` fire-and-forget — нет cooldown от `RelayCommand._isRunning`.
- Cold start / restart: SMTC `GetSessions` poll + WASAPI `IsActive`/peak → audible apps видны без pause/play.
- Lyrics fetch/display restored to working `29499da` behavior (lrclib get/search + plain fallback, 80ms line lead); LRU cache + nav prefetch kept on top.
- Lyrics cache: never downgrade good entry; recover empty from cache; skip-history neighbour only.
- Discord strip (когда процесс Discord запущен): справа от media через divider; mute mic / deafen / speak VU / Discord.exe volume; shell += `DiscordViewModel.Chrome` (~108, +50 при volume open), media сдвигается влево. RPC = StreamKit client `207646673902501888` + overlay token; первый запуск может запросить consent в Discord.

### Perf (сделано в аудите)

| Было | Стало |
|------|--------|
| `IsAppRunning` → `Process.GetProcesses` на каждый вызов | кэш имён процессов ~500ms + кэш tokens |
| Side `RefreshVolume(forceRefresh:true)` каждые 33ms | общий 400ms session refresh с primary |
| Parked watchdog 100ms | 400ms |
| Appearance `GetPixel` каждые 300ms | 1500ms + reuse `UISettings` |
| Sequential SMTC media props | `Task.WhenAll` + `DecodePixelWidth=64` |
| `Geometry.Parse` на каждый transport redraw | frozen static geometries |
| Dead Win+D P/Invoke surface | удалён |
| Publish | `PublishReadyToRun=true` |

### Хрупкое — не трогать без регрессии

- Demote delay / commit / `HoldPlayPlayDuringDemoteDelay`
- Empty-session grace + tick kick
- Seek guard / no-rewind `SyncTimeline` (Spotify stale Position)
- Track-skip arm + empty-title wait + known-music override
- `RetargetSessionKey` + transport lock (PlayPause переживает swap)
- Force sticky keys для divider swap
- Playing-set: peak только из solo; pair = SMTC-only
- Host region / attach split / reveal wipe

## Правила коммитов / агента

1. Сообщение: lowercase, без точки, одно короткое предложение.
2. В начале сессии — этот файл; перед концом контекста — обновить «Текущее состояние» / «Следующие шаги» + коммит.
3. Не коммить секреты; не раздувать scope.
4. После логического куска — коммит; запускай приложение сам.
5. Не переписывать host/SMTC parkable/demote «для красоты».

## Следующие шаги

1. Проверить Discord strip: consent RPC, mute/deafen в voice channel, VU при говорении, volume Discord.exe.
2. Вернуть структурные анимации блоков строго по матрице (сейчас полный snap).
3. Перевести content-clocks swap/track-skip на общий `MotionClock`.
4. Diff-based SMTC `RebuildSessions`; artwork content-hash; seek по клику.
