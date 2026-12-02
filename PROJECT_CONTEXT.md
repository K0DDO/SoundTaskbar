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
App.xaml(.cs)              mutex + Composition/AppComposition bootstrap → MainWindow(VM)
Composition/               manual DI root (gateways lifetime)
Abstractions/               IMediaSessionGateway, IAppVolumeGateway, ILyricsGateway,
                           IDiscordVoiceGateway, ITaskbarHost, ITaskbarAppearanceSource,
                           IChipVolumePresenter, IChipPresenter, ILyricsCoordinator,
                           IMediaOrchestrator, IWidgetStateSource,
                           IContentAnimator, ITransitionRunner, Timeline/*
Domain/                    Timeline pipeline, ChipVolumePresenter, LyricsCoordinator
MainWindow.xaml(.cs)       content-морфы + IContentAnimator; shell wiring
MainWindow.Motion.cs       ITransitionRunner → LayoutDirector
Motion/                    layout engine + TransitionRunner wrapper
ViewModels/                thin façades: MediaViewModel : IMediaOrchestrator,IChipPresenter
                           SideSessionViewModel / DiscordViewModel : IChipPresenter
Services/                  SMTC / WASAPI / Discord IPC / Lyrics / Host (implement gateways)
Helpers/                   LiveTimeline, DeferredAppVolume, MediaKindHelper, …
```

### Потоки данных

1. SMTC → `IMediaSessionGateway` → `MediaViewModel.RefreshAsync` (coalesce).
2. Per chip: `IMediaTimelinePipeline.OnSample` / `OnUiTick` → TimeText/Progress (единые live/sparse пороги).
3. Volume: `IChipVolumePresenter` ← `IAppVolumeGateway` + DeferredAppVolume (primary/side/discord).
4. Lyrics: `ILyricsCoordinator` ← `ILyricsGateway`; VM только форвардит bindings/events.
5. Layout: `WidgetStatePlanner` → `ITransitionRunner` → resolver → `LayoutDirector`. Content morphs через `IContentAnimator`.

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
- Ровно три геометрии: `Single` (play|paused), `PausedPlay` (paused+play **или** paused+paused, одни ширины), `PlayPlay` (play+play / lyrics+play). Других положений нет.
- **Временно:** структурные анимации блоков отключены (`SnapBlockLayout`, `Animate: false`).
- Content-анимации работают: divider cube-swap, track-skip cube/slide, timeline slash-morph, lyrics line rise.
- Ширины как в релизе **v0.2.0**: single=310, pause+play primary=282, play+play primary=250; lyrics+play = play+play.
- Переходы режимов: PresentationState всегда enqueue в coordinator (не дропается); shell width форсится по `WidgetMode`; video-notice авто-закрытие через ~2.2s.
- SoftResize parked chip мгновенный. Volume slider и collapse имени/времени синхронизированы.
- Compact left volume (paused+play): margins анимируются вместе с width (не snap); ParkedHost pinned — динамик не дёргается при открытии.
- Live/stream: общий `Domain/Timeline` pipeline (primary+side); wall-clock head; без snap-back на stale SMTC Position; у края `live`, иначе `-{lag}`. Таймбар в live не scrub'ится (`CanScrubProgress`).
- Пауза ≥1 мин → chip скрывается до следующего Play (`_hiddenUntilPlay`); иначе блок не пропадает.
- OOP швы: gateways + composition root; volume/lyrics/timeline/orchestrator/content/transition/chip interfaces.
- play+play→pause+play: `SnapParkedChipAgainstDivider` сжимает host и Right-align к divider.
- Prev/next: `PollTrackSkipAsync` fire-and-forget — нет cooldown от `RelayCommand._isRunning`.
- Rapid skip: `_captureEpoch` на каждом `ArmTrackSkip` — stale `CaptureAllFullAsync` не Apply'ится; sticky art сбрасывается при смене track key.
- Firefox SMTC AppId = `308046B0AF4A39CB` (не firefox.exe): `IsFirefoxAppId` / browser / icon / volume alias → process `firefox`.
- Cold start / restart: SMTC `GetSessions` poll + WASAPI `IsActive`/peak → audible apps видны без pause/play.
- Lyrics fetch/display restored to working `29499da` behavior (lrclib get/search + plain fallback, 80ms line lead); LRU cache + nav prefetch kept on top.
- Lyrics cache: never downgrade good entry; recover empty from cache; skip-history neighbour only.
- Discord strip (когда процесс Discord запущен + галка «Отображать Discord»): отдельный `DiscordRoot` на Canvas. **Centered taskbar** (`TaskbarAl=1`): dual `SetWindowRgn` — media (+lyrics) слева от Start/cluster, Discord у трея; divider скрыт. **Left-aligned**: media+Discord рядом слева от трея (как раньше). Без медиа — только Discord у трея. RPC = StreamKit client `207646673902501888` + overlay token. AUTHORIZE: `prompt=none` → consent. Лог: `%LocalAppData%\SoundTaskbar\discord_rpc.log`.
- play+play→pause+play demote: hold freeze `IsPlaying` + suppress PresentationState; commit ролей в `OnPlayPlayDemoting`; StateChanged во время Demote коалесцится в `_followUp` (не дропается) — иначе play+play залипал как paused+play; после demote coerce только `Single→PausedPlay`, не `PlayPlay→PausedPlay`; `SnapBlockLayout(Single)` всегда прячет parked (не pair); `ApplyPrimary` notifies PresentationState после `IsPlaying`.
- paused+play→play+play: side Toggle не крадёт `_primarySessionKey` (иначе swap + compact left); `SealPlayPlaySideExpand` сразу после SyncCollection; PlayPlay expand repair только при `Mode==PlayPlay && !IsPlayPlay` (не Snap на каждый poll); SyncCollection сбрасывает ExpandProgress при collapse expand.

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
- Seek guard / no-rewind `SyncTimeline` (Spotify stale Position); Telegram sparse SMTC: extrapolate via `LastUpdatedTime`, ignore rewind-to-stale, MaxSeekTime duration fallback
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

1. Регрессия centered-split: left-of-Start media + tray Discord; left-aligned fallback; Start HWND probe.
2. Регрессия после OOP: live rewind lag, volume/Discord, lyrics, play+play demote.
3. Вынести ApplyAll/demote из MediaViewModel в отдельный MediaSessionOrchestrator (сейчас façade).
4. Вернуть структурные анимации блоков строго по матрице (сейчас полный snap).
