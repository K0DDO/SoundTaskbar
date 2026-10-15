# SoundTaskbar

Медиа-контролы **в полосе Windows-таскбара** (слева от трея): обложка, название, prev / play / next, прогресс, громкость приложения. Источники — любой SMTC-плеер (Spotify, Яндекс Музыка, видео в браузере и т.д.).

## Требования

- Windows 10/11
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

## Умеет

- SMTC: title, artist, artwork, play/pause, next/prev (или seek ±10s)
- До двух видимых chip; геометрия правого имеет только три base-state: single, pause+play и play+play
- Per-app volume + VU
- Последовательные анимации через единый transition coordinator; одинаковые переходы переиспользуют общие примитивы

## Layout motion

`WidgetStatePlanner` — единственная точка выбора видимого layout. Он возвращает максимум
левый и правый chip. `TransitionCoordinator` последовательно переводит committed state
в последний desired state: текущая структурная анимация не отменяется и не пересекается
со следующей.

Левый chip не является новым базовым layout: сначала правый chip анимируется в один из
трёх `RightChipBase`, и только следующей фазой к нему добавляется paused/play/lyrics chip.
Отдельного paused+paused состояния нет.

Divider и содержимое левого chip имеют отдельные последовательные фазы. Исключение —
pause+play ↔ play+play: левый chip преобразуется на месте, без hide/show. Lyrics chip
появляется только после завершения поиска текста; video notice проигрывается как одна
неразрывная reveal → hold → hide sequence.

Одинаковые по playback-state chip меняются местами общим cube-swap. Если при перестановке
состояния различаются, выполняется полная последовательность hide → commit → show.
Mode/event handlers не должны реализовывать собственные версии этих анимаций.

Живой контекст для разработки: [`PROJECT_CONTEXT.md`](PROJECT_CONTEXT.md).
