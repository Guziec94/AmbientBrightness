# AmbientBrightness

Wieloplatformowa aplikacja w trayu (Avalonia UI, Windows / Linux): mierzy jasność otoczenia kamerą i automatycznie reguluje jasność wybranego monitora (lub wszystkich) według edytowalnej krzywej.

> Aplikacja jest rozwijana w stylu *vibe coding* (współtworzona z AI).

## Pobieranie
Najnowsze wydanie: [GitHub Releases (latest)](https://github.com/Guziec94/AmbientBrightness/releases/latest)
*(Wersje alpha / pre-release znajdziesz na stronie [wszystkich wydań](https://github.com/Guziec94/AmbientBrightness/releases).)*

## Wymagania
- .NET 8 SDK
- Kamera (USB / wbudowana)
- **Windows 10/11**: WMI (ekran wbudowany) lub DDC/CI w OSD monitora (monitory zewnętrzne).
- **Linux**: `/sys/class/backlight/*` (ekran wbudowany, wymagane uprawnienia zapisu np. reguła udev), `ddcutil` (monitory zewnętrzne, opcjonalne), `v4l-utils` (`v4l2-ctl`, opcjonalne do listy rozdzielczości/FPS).

## Uruchomienie
    dotnet run -c Release

## Publikacja do jednego pliku
Windows:
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

Linux:
    dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

## Funkcje
- **Tray (Avalonia `TrayIcon`)**: ikona słońca (złota = aktywna, szara = kamera zajęta).
  Menu PPM: `Automatycznie`, `Kamera zajęta — szczegóły…` (gdy niedostępna), `Ustaw jasność teraz`, `Ustawienia…`, `O programie…`, `Zakończ`. Kliknięcie otwiera ustawienia.
- **Wygląd i język**: wybór języka (`Polski` / `English`, zasoby `.resx`), motywu (`System` / `Jasny` / `Ciemny` z podglądem na żywo) oraz opcja `Uruchamiaj z systemem` (rejestr Windows lub `~/.config/autostart/ambientbrightness.desktop` na Linuxie).
- **Wybór kamery i monitora**: kamera zapamiętywana po nazwie z fallbackiem do indeksu; monitor: `Wszystkie monitory`, ekran wbudowany lub monitory zewnętrzne.
- **Parametry regulacji**: `Interwał pomiaru (s)` (`0–600`), `Wygładzanie (EMA)` (`0.05–1.00`), `Histereza (%)` (`0–20`).
- **Edytor krzywej**: oś X = jasność z kamery (`0–255`), oś Y = jasność monitora (`0–100%`). LPM zaznacza/przesuwa/dodaje punkt, PPM lub `Delete`/`Backspace` usuwa (min. 2). Zaznaczony punkt (pomarańczowy) można precyzyjnie przesuwać strzałkami (`±1`, z `Shift` `±5`). Stabilne sortowanie zachowuje zaznaczenie przy równym `Luma`.
- **Ustawienia kamery (`⚙`)**: rozdzielczości i obsługiwane FPS (DirectShow `IAMStreamConfig` na Windows / `v4l2-ctl` na Linuxie), suwak stałej ekspozycji (zakres `-13..0` na Windows; na Linuxie odczytywany z `v4l2-ctl --list-ctrls`) oraz opcjonalny podgląd na żywo (domyślnie wyłączony) z ramką, wskaźnikiem ładowania i rzeczywistym FPS.
- **Zwijana sekcja `Test odczytu`**: przyciski `Odczytaj`, `Ciągły odczyt jasności`, wynik (`Wynik: … / 255 → …%`) oraz checkbox `Debug` z parametrami kamery.
- **Przyciski i skróty**: `Zastosuj` (zapisuje i zostawia okno otwarte; przeładowuje przy zmianie języka), `Zapisz` (zawsze zamyka okno — przy nieprawidłowej krzywej odrzuca zmianę; nie jest `IsDefault`, więc `Enter` w polach liczbowych nie zamyka przypadkowo okna), `?` (`O programie…` z numerem wersji), `Esc` zamyka każde okno, potwierdzenie przy niezapisanych zmianach.
- **Obsługa zajętej kamery**: gdy inna aplikacja (np. Teams) używa kamery, utrzymywana jest ostatnia jasność, ikona szarzeje, a na Windows 11 w menu PPM pojawia się propozycja otwarcia ustawień współdzielenia kamery.

Ustawienia zapisują się w `%APPDATA%\AmbientBrightness\settings.json` (Windows) lub `~/.config/AmbientBrightness/settings.json` (Linux).

## Jak to działa
- Przy interwale `> 0 s` kamera otwierana jest tylko na czas pomiaru (kilka klatek rozgrzewki + 1 klatka pomiarowa); przy `0 s` lub w trybie ciągłego odczytu uchwyt `VideoCapture` jest współdzielony.
- Luminancja Rec.601 liczona bezpośrednio ze średniej BGR (`Cv2.Mean`).
- Stała (manualna) ekspozycja blokowana na poziomie `ExposureValue` zarówno w pomiarach, jak i w podglądzie.
- Wygładzanie (EMA) + konfigurowalna histereza, żeby jasność nie „pływała”.
- Backendy jasności:
  - Windows: WMI (laptop), DDC/CI przez `dxva2.dll` (monitory zewnętrzne — wymaga włączonego DDC/CI w OSD monitora).
  - Linux: `/sys/class/backlight/*` (laptop), `ddcutil` VCP `0x10` (monitory zewnętrzne, z cache listy wyświetlaczy).

## Testy
    dotnet run --project tests/AmbientBrightness.Tests/AmbientBrightness.Tests.csproj

Lekki zestaw testów (bez dodatkowych zależności NuGet) sprawdzający `BrightnessMapper` oraz parsery `LinuxV4l2Interop` i `LinuxDdcBackend`.

## Znane ograniczenia
- Część sterowników ignoruje ręczną ekspozycję (`AutoExposure = 0.25` w DirectShow / `1` w V4L2) — czułość zależy od sprzętu.
- Włączenie „Współdzielenia kamery wielu aplikacjom” w Windows 11 pozwala używać kamery równolegle z Teams, ale może ograniczyć wybór rozdzielczości (np. tylko `1280×720`).
- Ścieżka Linuxa kompiluje się pod `net8.0`, ale nie była testowana na fizycznym środowisku Linux.

## Struktura projektu
- `App.axaml` / `App.axaml.cs` / `Program.cs` — start aplikacji Avalonia (`FluentTheme`, motyw, język).
- `Configuration/` — ustawienia (`AppSettings`), punkty krzywej (`CurvePoint`), autostart Windows/Linux (`Autostart`).
- `Platform/` — uruchamianie krótkich narzędzi CLI z timeoutem (`ProcessRunner`).
- `Resources/` — zasoby `.resx` (`Strings.resx`, `Strings.en.resx`) i typowany wrapper (`Strings.cs`).
- `Camera/`:
  - wspólne: `CameraPlatform`, `CameraLightSensor`, `CameraPreviewService`, `CameraModels`.
  - `Windows/` — `DirectShowInterop` (enumeracja kamer i `IAMStreamConfig`).
  - `Linux/` — `LinuxV4l2Interop` (`/sys/class/video4linux` z filtrem `index == 0`, `v4l2-ctl`).
- `Brightness/`:
  - wspólne: `BrightnessMapper`, `IBrightnessBackend`, `MonitorOption`, `BrightnessController`.
  - `Windows/` — `WmiBrightnessBackend`, `DdcBrightnessBackend`, `MonitorNative`.
  - `Linux/` — `LinuxBacklightBackend`, `LinuxDdcBackend`.
- `UI/` — tray (`TrayApp`), ikona (`TrayIconFactory`), wspólne helpery layoutu (`UiHelpers`), edytor krzywej (`CurveEditorControl`), okna (`SettingsWindow`, `CameraSettingsWindow`, `AboutWindow`, `DialogWindow`).
- `tests/AmbientBrightness.Tests/` — testy jednostkowe mapowania krzywej i parserów Linux.
