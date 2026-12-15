# SoundTaskbar

Медиа-контролы прямо в полосе Windows-таскбара — слева от трея, без отдельного окна.

Обложка, title / artist, prev · play/pause · next, прогресс, per-app volume и VU. Источники — любой SMTC-плеер: Spotify, Яндекс Музыка, видео в браузере и другие.

<p align="center">
  <img src="screenshots/music_with_lyrics.png" alt="Lyrics + Spotify" width="820" />
</p>

<p align="center"><sub>Текст песни рядом с треком — lyrics mode</sub></p>

<p align="center">
  <img src="screenshots/paused_music_and_live_stream.png" alt="Paused music + live stream" width="820" />
</p>

<p align="center"><sub>Paused chip + live stream в браузере — два источника сразу</sub></p>

## Умеет

- **SMTC** — title, artist, artwork, play/pause, next/prev (или seek ±10s для видео)
- **До двух chip** — ровно три геометрии правого: `Single`, `PausedPlay`, `PlayPlay`
- **Lyrics** — строка текста слева от трека (LRCLIB)
- **Live / stream** — метка `live`, без scrub на live-таймлайне
- **Per-app volume + VU** — слайдер по клику на динамик, без master volume
- **Discord strip** — mute / deafen / громкость у трея (опционально)
- **Плавные переходы** — единый `TransitionCoordinator`, общие примитивы анимаций

## Требования

- Windows 10 / 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Запуск

```powershell
cd C:\Users\dima4ka\Documents\VScode\SoundTaskbar
dotnet run --project src/SoundTaskbar
```

Правый клик по виджету → автозапуск / перезапуск / выход.

Портативный exe:

```powershell
dotnet publish src/SoundTaskbar -p:PublishProfile=win-x64   # → dist\SoundTaskbar.exe
```

Автозапуск пишет в `HKCU\...\Run` только для published exe (не Debug / `dotnet run`).

## Layout

`WidgetStatePlanner` выбирает видимый layout (максимум левый + правый chip).  
`TransitionCoordinator` последовательно ведёт committed → latest desired: текущая структурная анимация не отменяется и не пересекается со следующей.

| Режим | Вид |
|-------|-----|
| **Single** | один chip ~310px |
| **PausedPlay** | paused + play / paused + paused — одни ширины |
| **PlayPlay** | play + play или lyrics + play |

Левый chip — дополнение: сначала правый переходит в нужный base, затем появляется add-on.  
Одинаковые по playback chip меняются cube-swap; разные — hide → commit → show.

Живой контекст разработки: [`PROJECT_CONTEXT.md`](PROJECT_CONTEXT.md).
